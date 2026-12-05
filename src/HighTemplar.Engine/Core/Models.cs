namespace HighTemplar.Engine;

public sealed record Outcome(bool Ok, ReasonCode Reason = ReasonCode.None, string Message = "")
{
    public static Outcome Success { get; } = new(true);
    public static Outcome Fail(ReasonCode reason, string? message = null) => new(false, reason, message ?? Reasons.Describe(reason));
}

public sealed record Transcript(
    Guid Id, DateTimeOffset CreatedAt, DictationMode Mode, string RawText, string? TransformedText,
    TranscriptStatus Status, ReasonCode Reason = ReasonCode.None, string TargetProcess = "")
{
    public string BestText => string.IsNullOrWhiteSpace(TransformedText) ? RawText : TransformedText!;
}

public interface IClock
{
    DateTimeOffset UtcNow { get; }
    /// <summary>Monotonic milliseconds.</summary>
    long NowMs { get; }
    Task DelayAsync(TimeSpan delay, CancellationToken ct);
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    public long NowMs => Environment.TickCount64;
    public Task DelayAsync(TimeSpan delay, CancellationToken ct) => Task.Delay(delay, ct);
}

public static class TextRules
{
    /// <summary>True when the text has no letter or number (empty, whitespace, punctuation only).</summary>
    public static bool IsEmptyTake(string? text) => string.IsNullOrWhiteSpace(text) || !text.Any(char.IsLetterOrDigit);
}

public sealed record DictationOptions
{
    public SegmentationOptions Segmentation { get; init; } = new();
    public InsertPreference InsertPreference { get; init; } = InsertPreference.InsertRawOnTransformFailure;
    public ClipboardPolicy ClipboardPolicy { get; init; } = ClipboardPolicy.KeepDictatedText;
    public DictationMode Mode { get; init; } = DictationMode.Clean;
    public RetryOptions Retry { get; init; } = new();
    public IReadOnlyList<string> Vocabulary { get; init; } = [];
    public IReadOnlyList<string> Hints { get; init; } = [];
}

public interface IDictationSettings { DictationOptions Current { get; } }
public sealed class InMemoryDictationSettings(DictationOptions? initial = null) : IDictationSettings
{
    public DictationOptions Current { get; set; } = initial ?? new();
}
