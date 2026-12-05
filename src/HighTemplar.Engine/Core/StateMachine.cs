namespace HighTemplar.Engine;

public sealed record StateChange(DictationState From, DictationState To, ReasonCode Reason, DateTimeOffset At);

public sealed class InvalidStateTransitionException(DictationState from, DictationState to)
    : InvalidOperationException($"Invalid dictation transition {from} -> {to}.")
{
    public DictationState From { get; } = from;
    public DictationState To { get; } = to;
}

public sealed class DictationStateMachine(IClock? clock = null)
{
    static readonly Dictionary<DictationState, DictationState[]> Allowed = new()
    {
        [DictationState.Idle] = [DictationState.Arming],
        [DictationState.Arming] = [DictationState.Listening, DictationState.Failed, DictationState.Idle],
        [DictationState.Listening] = [DictationState.Segmenting, DictationState.Completed, DictationState.Failed, DictationState.Idle],
        [DictationState.Segmenting] = [DictationState.Transcribing, DictationState.Listening, DictationState.Completed, DictationState.Failed, DictationState.Idle],
        [DictationState.Transcribing] = [DictationState.Transforming, DictationState.Completed, DictationState.Failed, DictationState.Idle],
        [DictationState.Transforming] = [DictationState.Inserting, DictationState.Completed, DictationState.Failed, DictationState.Idle],
        [DictationState.Inserting] = [DictationState.Completed, DictationState.Failed, DictationState.Idle],
        [DictationState.Completed] = [DictationState.Idle, DictationState.Arming, DictationState.Listening],
        [DictationState.Failed] = [DictationState.Idle, DictationState.Arming, DictationState.Listening],
    };

    readonly IClock _clock = clock ?? new SystemClock();
    readonly object _gate = new();
    public DictationState State { get; private set; } = DictationState.Idle;
    public event EventHandler<StateChange>? Changed;

    public static bool IsValid(DictationState from, DictationState to) => Allowed[from].Contains(to);
    public bool CanTransition(DictationState to) { lock (_gate) return IsValid(State, to); }

    public void Transition(DictationState to, ReasonCode reason = ReasonCode.None)
    {
        StateChange change;
        lock (_gate)
        {
            if (!IsValid(State, to)) throw new InvalidStateTransitionException(State, to);
            change = new(State, to, reason, _clock.UtcNow);
            State = to;
        }
        Changed?.Invoke(this, change);
    }

    public bool TryTransition(DictationState to, ReasonCode reason = ReasonCode.None)
    {
        try { Transition(to, reason); return true; } catch (InvalidStateTransitionException) { return false; }
    }

    /// <summary>Cancel or reset: any non-idle state may go to Idle.</summary>
    public void Reset(ReasonCode reason = ReasonCode.Cancelled)
    {
        lock (_gate) { if (State == DictationState.Idle) return; }
        TryTransition(DictationState.Idle, reason);
    }
}
