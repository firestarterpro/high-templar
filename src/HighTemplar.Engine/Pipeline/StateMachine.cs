namespace HighTemplar.Engine;

public sealed record StateChange(DictationState From, DictationState To, ReasonCode Reason, DateTimeOffset At);

public sealed class InvalidTransitionException(DictationState from, DictationState to)
    : InvalidOperationException($"Dictation cannot move from {from} to {to}.")
{
    public ReasonCode Reason => ReasonCode.InvalidTransition;
}

/// <summary>
/// The single explicit state machine for tap, hold-to-talk and hands-free:
/// Idle → Arming → Listening → Segmenting → Transcribing → Transforming → Inserting → Completed/Failed.
/// Cancellation can return to Idle from any active state.
/// </summary>
public sealed class DictationStateMachine(IClock clock)
{
    static readonly Dictionary<DictationState, DictationState[]> Allowed = new()
    {
        [DictationState.Idle] = [DictationState.Arming],
        [DictationState.Arming] = [DictationState.Listening, DictationState.Failed, DictationState.Idle],
        [DictationState.Listening] = [DictationState.Segmenting, DictationState.Idle, DictationState.Failed],
        [DictationState.Segmenting] = [DictationState.Transcribing, DictationState.Listening, DictationState.Completed, DictationState.Failed, DictationState.Idle],
        [DictationState.Transcribing] = [DictationState.Transforming, DictationState.Inserting, DictationState.Completed, DictationState.Failed, DictationState.Idle],
        [DictationState.Transforming] = [DictationState.Inserting, DictationState.Completed, DictationState.Failed, DictationState.Idle],
        [DictationState.Inserting] = [DictationState.Completed, DictationState.Failed, DictationState.Idle],
        // A finished or failed take can be followed by the next segment of a hands-free session, a new session, or rest.
        [DictationState.Completed] = [DictationState.Idle, DictationState.Arming, DictationState.Listening, DictationState.Segmenting, DictationState.Failed],
        [DictationState.Failed] = [DictationState.Idle, DictationState.Arming, DictationState.Listening, DictationState.Segmenting]
    };

    /// <summary>History exists for diagnostics and tests; the newest entries are kept so a long-running app does not grow without bound.</summary>
    public const int MaxHistory = 256;

    readonly object gate = new();
    readonly List<StateChange> history = [];

    public DictationState State { get; private set; } = DictationState.Idle;
    public event Action<StateChange>? Changed;

    public IReadOnlyList<StateChange> History { get { lock (gate) return history.ToArray(); } }
    public bool IsActive => State is not (DictationState.Idle or DictationState.Completed or DictationState.Failed);

    public static bool IsAllowed(DictationState from, DictationState to) => Allowed[from].Contains(to);

    public bool TryTransition(DictationState to, ReasonCode reason = ReasonCode.None)
    {
        StateChange change;
        lock (gate)
        {
            if (!IsAllowed(State, to)) return false;
            change = new StateChange(State, to, reason, clock.UtcNow);
            State = to;
            history.Add(change);
            if (history.Count > MaxHistory) history.RemoveRange(0, history.Count - MaxHistory);
        }
        if (Changed is { } handlers)
        {
            // Each subscriber is isolated: a throwing UI handler must not break a state change in the middle of a take.
            foreach (var h in handlers.GetInvocationList().Cast<Action<StateChange>>())
            {
                try { h(change); } catch (Exception) { }
            }
        }
        return true;
    }

    public void Transition(DictationState to, ReasonCode reason = ReasonCode.None)
    {
        if (!TryTransition(to, reason)) throw new InvalidTransitionException(State, to);
    }

    /// <summary>Return to Idle from anywhere (cancel, session end). No-op when already Idle.</summary>
    public void ReturnToIdle(ReasonCode reason = ReasonCode.None)
    {
        if (State == DictationState.Idle) return;
        // Completed/Failed/active states all allow Idle.
        Transition(DictationState.Idle, reason);
    }
}
