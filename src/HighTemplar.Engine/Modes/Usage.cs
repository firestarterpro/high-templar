namespace HighTemplar.Engine;

/// <summary>User-adjustable limits. Defaults follow the owner's Groq free-plan limits (2026-12-04) and the clipboard cap decision.</summary>
public sealed record UsageCaps
{
    public int TextTokensPerDay { get; init; } = 200_000;
    public int TextRequestsPerDay { get; init; } = 1_000;
    public int AudioSecondsPerDay { get; init; } = 28_800;
    /// <summary>Largest clipboard excerpt sent with a rewrite.</summary>
    public int ClipboardTokenCap { get; init; } = 1_500;
    public double WarnFraction { get; init; } = 0.8;
}

public sealed record UsageDay(DateOnly Day, int SpeechRequests, double AudioSeconds, int TextRequests, long InputTokens, long OutputTokens, int RateLimitHits);

public sealed record UsageSnapshot(DateOnly Day, int SpeechRequests, double AudioSeconds, int TextRequests, long TextTokens, int RateLimitHits,
    double AudioFraction, double TextTokenFraction, double TextRequestFraction, bool Warn, bool AtCap);

public interface IUsageMeter
{
    void RecordSpeech(int requests, double audioSeconds, bool rateLimited);
    void RecordText(int requests, long inputTokens, long outputTokens, bool rateLimited);
    UsageSnapshot Snapshot(UsageCaps caps);
}

public sealed class NullUsageMeter : IUsageMeter
{
    public void RecordSpeech(int requests, double audioSeconds, bool rateLimited) { }
    public void RecordText(int requests, long inputTokens, long outputTokens, bool rateLimited) { }
    public UsageSnapshot Snapshot(UsageCaps caps) => new(default, 0, 0, 0, 0, 0, 0, 0, 0, false, false);
}

/// <summary>
/// Counts calls, estimated tokens and audio seconds per UTC day (Groq reports days in UTC). Counts only: no text, no audio.
/// Token figures are estimates (characters divided by four), so the meter warns early rather than claiming exactness.
/// </summary>
public sealed class UsageMeter(IClock clock) : IUsageMeter
{
    readonly object gate = new();
    readonly Dictionary<DateOnly, UsageDay> days = [];
    public event Action? Changed;

    DateOnly Today => DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);

    public IReadOnlyList<UsageDay> History { get { lock (gate) return days.Values.OrderBy(d => d.Day).TakeLast(30).ToList(); } }

    public void Load(IEnumerable<UsageDay> history) { lock (gate) foreach (var d in history) days[d.Day] = d; }

    void Update(Func<UsageDay, UsageDay> change)
    {
        lock (gate) days[Today] = change(days.TryGetValue(Today, out var d) ? d : new(Today, 0, 0, 0, 0, 0, 0));
        Changed?.Invoke();
    }

    public void RecordSpeech(int requests, double audioSeconds, bool rateLimited) =>
        Update(d => d with { SpeechRequests = d.SpeechRequests + requests, AudioSeconds = d.AudioSeconds + audioSeconds, RateLimitHits = d.RateLimitHits + (rateLimited ? 1 : 0) });

    public void RecordText(int requests, long inputTokens, long outputTokens, bool rateLimited) =>
        Update(d => d with { TextRequests = d.TextRequests + requests, InputTokens = d.InputTokens + inputTokens, OutputTokens = d.OutputTokens + outputTokens, RateLimitHits = d.RateLimitHits + (rateLimited ? 1 : 0) });

    public UsageSnapshot Snapshot(UsageCaps caps)
    {
        UsageDay d;
        lock (gate) d = days.TryGetValue(Today, out var x) ? x : new(Today, 0, 0, 0, 0, 0, 0);
        double audio = caps.AudioSecondsPerDay <= 0 ? 0 : d.AudioSeconds / caps.AudioSecondsPerDay;
        long tokens = d.InputTokens + d.OutputTokens;
        double tok = caps.TextTokensPerDay <= 0 ? 0 : (double)tokens / caps.TextTokensPerDay;
        double req = caps.TextRequestsPerDay <= 0 ? 0 : (double)d.TextRequests / caps.TextRequestsPerDay;
        double worst = Math.Max(audio, Math.Max(tok, req));
        return new(d.Day, d.SpeechRequests, d.AudioSeconds, d.TextRequests, tokens, d.RateLimitHits, audio, tok, req, worst >= caps.WarnFraction, worst >= 1);
    }
}
