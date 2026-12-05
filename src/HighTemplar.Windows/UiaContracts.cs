namespace HighTemplar.Windows;

/// <summary>What UI Automation says about the focused element. <see cref="Known"/> is false when UIA could not answer.</summary>
public sealed record UiaEvidence(bool Known, bool IsPassword, bool SupportsValueWrite, string ControlType);

public interface IUiaProbe { UiaEvidence ReadFocused(); }

/// <summary>
/// Optional non-blocking form of <see cref="IUiaProbe"/>. A probe that implements it never blocks the caller and honours cancellation;
/// <see cref="WinTargetService"/> prefers it over wrapping the synchronous call in a pool task.
/// </summary>
public interface IUiaProbeAsync { Task<UiaEvidence> ReadFocusedAsync(CancellationToken ct); }

/// <summary>
/// Confirmed: written and read back. NotApplicable: nothing was written (the caller may paste). Failed: the write did not happen
/// (the caller may paste). WrittenUnverified: the text may be in the field (the write was issued but the read-back differed, threw
/// or never came back), so the caller must NOT paste it a second time.
/// </summary>
public enum UiaInsertOutcome { Confirmed, NotApplicable, Failed, WrittenUnverified }

/// <summary>
/// Writes text into the focused element through UI Automation. Only the one case that is safe and provable is allowed: a writable
/// ValuePattern that is currently EMPTY and not a password field, with the value read back afterwards. Anything else returns
/// NotApplicable so the caller falls back to paste. A non-empty field is never overwritten.
/// </summary>
public interface IUiaInserter { UiaInsertOutcome TryInsertIntoEmptyField(string text); }

/// <summary>
/// Optional non-blocking form of <see cref="IUiaInserter"/>, bounded by the implementation. <paramref name="targetStillForeground"/> is
/// evaluated by the implementation right before it writes (on its own worker thread): when it returns false nothing is written.
/// Cancelling <paramref name="ct"/> abandons the request: if the write has not been issued yet it never will be, and the returned
/// outcome says so (<see cref="UiaInsertOutcome.Failed"/>) or says that it may have landed (<see cref="UiaInsertOutcome.WrittenUnverified"/>).
/// </summary>
public interface IUiaInserterAsync { Task<UiaInsertOutcome> TryInsertIntoEmptyFieldAsync(string text, Func<bool> targetStillForeground, CancellationToken ct); }

/// <summary>
/// The one piece of shared state between a UIA write running on the worker thread and the caller that may give up on it.
/// Idle (0) goes to Writing (1) when the worker is about to issue the write, or to Abandoned (2) when the caller gives up first;
/// the two transitions are compare-and-swap on one variable, so exactly one of them can win. The caller reports "nothing was
/// written" only when it won the Abandoned transition, and the worker writes only when it won the Writing transition.
/// </summary>
public sealed class UiaWriteGate
{
    const int Idle = 0, Writing = 1, Abandoned = 2;
    int state;

    /// <summary>Worker side: true when the write may be issued (the caller has not abandoned the request).</summary>
    public bool TryBeginWrite() => Interlocked.CompareExchange(ref state, Writing, Idle) == Idle;
    /// <summary>Caller side: true when the request was abandoned before any write was issued, so it can never land.</summary>
    public bool TryAbandon() => Interlocked.CompareExchange(ref state, Abandoned, Idle) == Idle;
    public bool IsAbandoned => Volatile.Read(ref state) == Abandoned;
    public bool WriteStarted => Volatile.Read(ref state) == Writing;
}

/// <summary>Maps the result of a worker call to a <see cref="UiaInsertOutcome"/>; kept separate from FlaUI so the duplicate-paste rules are unit tested.</summary>
public static class UiaInsertRunner
{
    /// <summary>
    /// Runs <see cref="UiaLogic.Insert"/> on the worker as ONE request bounded by <paramref name="timeout"/> (slot wait and run share it).
    /// A call that did not complete (timeout, cancellation, wedged worker, fault) is abandoned through <see cref="UiaWriteGate"/>:
    /// if the write had not started it never will and the result is Failed; if it had, the field may hold the text and the result is
    /// WrittenUnverified, so the caller never pastes it a second time. Cancellation does not throw: the caller decides what to do with it.
    /// </summary>
    public static async Task<UiaInsertOutcome> RunAsync<TSession>(UiaThreadWorker<TSession> worker, Func<TSession, IUiaFocusedElement?> focused,
        string text, Func<bool> targetStillForeground, TimeSpan timeout, CancellationToken ct) where TSession : class
    {
        var gate = new UiaWriteGate();
        UiaCallResult<UiaInsertOutcome> r;
        try
        {
            r = await worker.RunAsync(session =>
            {
                if (gate.IsAbandoned) return UiaInsertOutcome.NotApplicable; // gave up while queued or starting: do not even read the focused element
                return UiaLogic.Insert(focused(session), text, targetStillForeground, gate.TryBeginWrite);
            }, timeout, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return gate.TryAbandon() ? UiaInsertOutcome.Failed : UiaInsertOutcome.WrittenUnverified;
        }
        if (r.Status == UiaCallStatus.Completed) return r.Value;
        return gate.TryAbandon() ? UiaInsertOutcome.Failed : UiaInsertOutcome.WrittenUnverified;
    }
}
