namespace HighTemplar.Engine;

public enum DiagnosticKind
{
    StateChanged, SessionStarted, SessionEnded, TranscriptionResult, TransformResult, TargetCheck,
    InsertionResult, ClipboardResult, TakeCompleted, Persistence, AudioLevel
}

/// <summary>
/// Privacy-safe event for one step of a take. Deliberately has no free-text member: only identifiers, enums, counts and durations,
/// so transcript text, audio, keys and clipboard contents cannot be written by construction.
/// </summary>
public sealed record DiagnosticEvent
{
    public DateTimeOffset Timestamp { get; init; }
    public DiagnosticKind Kind { get; init; }
    public Guid SessionId { get; init; }
    public Guid? TakeId { get; init; }
    public DictationState? FromState { get; init; }
    public DictationState? ToState { get; init; }
    public RecordingStyle? Style { get; init; }
    public ProviderId Provider { get; init; }
    public int RetryCount { get; init; }
    public long DurationMs { get; init; }
    public TargetClass TargetClass { get; init; }
    public InsertionStrategy Strategy { get; init; }
    public InsertionOutcome Insertion { get; init; }
    public TransformOutcome Transform { get; init; }
    public TakeOutcome? Outcome { get; init; }
    public ReasonCode Reason { get; init; }
    public ReasonCode ClipboardReason { get; init; }
    /// <summary>The cloud transcription failed and the offline engine was used.</summary>
    public bool UsedFallback { get; init; }
    /// <summary>A clipboard excerpt was sent with the rewrite (the content is never recorded).</summary>
    public bool ClipboardUsed { get; init; }
    /// <summary>Correlates a take with the Logi Cool J command that started it (Phase 6).</summary>
    public Guid? LogiCommandId { get; init; }
    /// <summary>Loudest sample as a percent of full scale (AudioLevel events). A number only, never audio.</summary>
    public int? PeakPercent { get; init; }
    /// <summary>Average loudness (RMS) as a percent of full scale (AudioLevel events).</summary>
    public int? RmsPercent { get; init; }
    /// <summary>Milliseconds the voice detector judged to be speech (AudioLevel events).</summary>
    public long? VoicedMs { get; init; }
}

/// <summary>Running loudness figures for a stretch of audio. Separate from diagnostics so it is unit testable.</summary>
public sealed class AudioLevelMeter
{
    int peak; double sumSquares; long count;
    public void Add(ReadOnlySpan<short> samples)
    {
        foreach (short v in samples)
        {
            int a = v == short.MinValue ? 32768 : Math.Abs((int)v);
            if (a > peak) peak = a;
            sumSquares += (double)v * v;
        }
        count += samples.Length;
    }
    public int PeakPercent => (int)Math.Round(peak * 100.0 / 32768);
    public int RmsPercent => count == 0 ? 0 : (int)Math.Round(Math.Sqrt(sumSquares / count) * 100.0 / 32768);
}

public interface IDiagnostics { void Record(DiagnosticEvent e); }

public sealed class NullDiagnostics : IDiagnostics { public void Record(DiagnosticEvent e) { } }
