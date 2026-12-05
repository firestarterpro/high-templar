using HighTemplar.Engine;

namespace HighTemplar.Application;

/// <summary>What shutdown needs to know about a running dictation session.</summary>
public interface IShutdownSession
{
    bool IsActive { get; }
    /// <summary>Finish the take in flight (transcribe, rewrite, save, insert) and end the session.</summary>
    Task StopAsync();
    /// <summary>Abandon the session: stop recording and cancel in-flight provider calls. Transcripts already saved are kept.</summary>
    Task CancelAsync();
}

/// <summary><see cref="IShutdownSession"/> over the real <see cref="DictationService"/>.</summary>
public sealed class DictationShutdownSession(DictationService dictation) : IShutdownSession
{
    /// <summary>The coordinator's session, not the state machine: the state can read Idle, Completed or Failed while the session is still draining.</summary>
    public bool IsActive => dictation.IsActive;
    public Task StopAsync() => dictation.StopAsync();
    public Task CancelAsync() => dictation.CancelAsync();
}

/// <summary>How long each shutdown step may take before the next one runs regardless.</summary>
public sealed record ShutdownBudget(TimeSpan Stop, TimeSpan Cancel, TimeSpan Dispose)
{
    /// <summary>How long queued input work (a hold-to-talk start or stop still in flight) may take to settle before shutdown goes on.</summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromSeconds(3);

    public static ShutdownBudget Default { get; } = new(TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
}

/// <summary>
/// Ordered, bounded application shutdown. An active session is stopped first (so the take being transcribed is saved, not abandoned),
/// and cancelled if that overruns its budget; only then are the owned objects disposed, in the order given, each in its own guard so one
/// failure or hang cannot stop the rest, and a step that blocks synchronously is bounded too because every step runs on its own thread.
/// It never throws, so the host can always exit afterwards.
/// </summary>
public static class AppShutdown
{
    /// <param name="owned">Disposed in this order. Each may be <see cref="IAsyncDisposable"/>, <see cref="IDisposable"/> or null.</param>
    /// <param name="onProblem">Receives a short description (never text from a transcript) of a step that failed or timed out.</param>
    /// <param name="settle">Work already queued that must finish before the session is judged, bounded by <see cref="ShutdownBudget.Settle"/>.
    /// For hold-to-talk: its queued start or stop, so the session is not stopped twice or disposed under a start still opening.</param>
    public static async Task RunAsync(IShutdownSession? session, ShutdownBudget budget, IEnumerable<object?> owned, Action<string>? onProblem = null,
        Func<Task>? settle = null)
    {
        void Problem(string text) { try { onProblem?.Invoke(text); } catch (Exception) { } }

        if (settle is not null) await Bounded(settle, budget.Settle, Problem, "settle");

        try
        {
            if (session is { IsActive: true })
            {
                if (!await Bounded(session.StopAsync, budget.Stop, Problem, "stop"))
                    await Bounded(session.CancelAsync, budget.Cancel, Problem, "cancel");
            }
        }
        catch (Exception e) { Problem($"session: {e.GetType().Name}"); }

        foreach (var item in owned)
        {
            if (item is null) continue;
            try
            {
                if (item is IAsyncDisposable asyncDisposable) await Bounded(() => asyncDisposable.DisposeAsync().AsTask(), budget.Dispose, Problem, item.GetType().Name);
                else if (item is IDisposable disposable) await Bounded(() => { disposable.Dispose(); return Task.CompletedTask; }, budget.Dispose, Problem, item.GetType().Name);
            }
            catch (Exception e) { Problem($"{item.GetType().Name}: {e.GetType().Name}"); }
        }
    }

    /// <summary>True when the step finished within the budget without failing. A step that overruns keeps running unobserved.</summary>
    static async Task<bool> Bounded(Func<Task> step, TimeSpan budget, Action<string> problem, string name)
    {
        Task task;
        // A dedicated thread, started at once: the synchronous part of a step (a Dispose that blocks) is inside the budget as well, and the
        // wait never sits in the thread pool queue. A step that hangs keeps its thread but no longer holds up shutdown.
        try { task = Task.Factory.StartNew(step, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap(); }
        catch (Exception e) { problem($"{name}: {e.GetType().Name}"); return false; }
        using var timer = new CancellationTokenSource();
        var winner = await Task.WhenAny(task, Task.Delay(budget, timer.Token));
        if (winner != task) { problem($"{name}: timed out"); _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); return false; }
        timer.Cancel();
        if (task.IsFaulted) { problem($"{name}: {task.Exception!.GetBaseException().GetType().Name}"); return false; }
        return !task.IsCanceled;
    }
}
