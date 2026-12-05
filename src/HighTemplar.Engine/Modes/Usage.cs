namespace HighTemplar.Engine;

/// <summary>
/// User-adjustable limits. Defaults follow the owner's Groq free-plan limits (2026-12-04) and the clipboard cap decision.
/// The per-minute, per-hour and speech-per-day numbers (owner decision, 2026-12-05) are the owner's own Groq free-plan values for the two calls
/// High Templar itself makes: speech-to-text (20 requests per minute, 2,000 per day, 7,200 audio seconds per hour, 28,800 per day) and the
/// text rewrite on a gpt-oss-20b class model (30 requests per minute, 1,000 per day, 8,000 tokens per minute, 200,000 per day). They are not
/// Groq constants: change them here if the plan changes. A value of zero or less switches that one limit off. A settings file saved before these
/// fields existed simply takes the defaults. High Templar enforces only these immediate provider limits; choosing or balancing models across
/// projects is not its job.
/// </summary>
public sealed record UsageCaps
{
    public int TextTokensPerDay { get; init; } = 200_000;
    public int TextRequestsPerDay { get; init; } = 1_000;
    public int AudioSecondsPerDay { get; init; } = 28_800;
    public int SpeechRequestsPerMinute { get; init; } = 20;
    public int SpeechRequestsPerDay { get; init; } = 2_000;
    public int SpeechAudioSecondsPerHour { get; init; } = 7_200;
    public int TextRequestsPerMinute { get; init; } = 30;
    public int TextTokensPerMinute { get; init; } = 8_000;
    /// <summary>Largest clipboard excerpt sent with a rewrite.</summary>
    public int ClipboardTokenCap { get; init; } = 1_500;
    public double WarnFraction { get; init; } = 0.8;
}

public sealed record UsageDay(DateOnly Day, int SpeechRequests, double AudioSeconds, int TextRequests, long InputTokens, long OutputTokens, int RateLimitHits);

public sealed record UsageSnapshot(DateOnly Day, int SpeechRequests, double AudioSeconds, int TextRequests, long TextTokens, int RateLimitHits,
    double AudioFraction, double TextTokenFraction, double TextRequestFraction, bool Warn, bool AtCap);

/// <summary>The provider-limit windows High Templar watches. Read-only vocabulary for <see cref="ProviderCapacity"/>.</summary>
public enum LimitWindowId
{
    SpeechRequestsPerMinute, SpeechRequestsPerDay, SpeechAudioSecondsPerHour, SpeechAudioSecondsPerDay,
    TextRequestsPerMinute, TextRequestsPerDay, TextTokensPerMinute, TextTokensPerDay
}

/// <summary>One window: how much is used, the limit (0 means not enforced), and the seconds until capacity frees (0 when not full).</summary>
public sealed record LimitWindowStatus(LimitWindowId Window, double Used, double Limit, double SecondsUntilFree);

/// <summary>Read-only provider usage and capacity for another system to read later. Counts only; never text or audio.</summary>
public sealed record ProviderCapacity(DateTimeOffset At, IReadOnlyList<LimitWindowStatus> Windows)
{
    public static ProviderCapacity Empty { get; } = new(default, []);
}

/// <summary>The result of asking to make a provider call. When denied, <see cref="Blocking"/> and <see cref="RetryAfter"/> say which window and how long.</summary>
public sealed record LimitAdmission(bool Admitted, LimitWindowId? Blocking, TimeSpan RetryAfter)
{
    public static LimitAdmission Yes { get; } = new(true, null, TimeSpan.Zero);
}

/// <summary>
/// Admission before a provider call, so a predictable 429 is never produced. A full window that frees within the wait bound is awaited
/// (cancellable); otherwise the call is denied and the caller falls back or fails plainly. Only admitted calls are recorded.
/// </summary>
public interface IProviderLimiter
{
    Task<LimitAdmission> AdmitSpeechAsync(double audioSeconds, UsageCaps caps, CancellationToken ct);
    Task<LimitAdmission> AdmitTextAsync(long estimatedTokens, UsageCaps caps, CancellationToken ct);
    ProviderCapacity Capacity(UsageCaps caps);
}

/// <summary>Turns a denied admission into a non-transient provider failure, so the existing retry and fallback paths handle it without a provider call.</summary>
public static class ProviderLimiting
{
    public static async Task AdmitSpeechOrThrowAsync(IUsageMeter meter, double audioSeconds, UsageCaps caps, CancellationToken ct)
    {
        if (meter is IProviderLimiter limiter) Check(await limiter.AdmitSpeechAsync(audioSeconds, caps, ct));
    }

    public static async Task AdmitTextOrThrowAsync(IUsageMeter meter, long estimatedTokens, UsageCaps caps, CancellationToken ct)
    {
        if (meter is IProviderLimiter limiter) Check(await limiter.AdmitTextAsync(estimatedTokens, caps, ct));
    }

    static void Check(LimitAdmission a)
    {
        if (!a.Admitted)
            throw new ProviderException(ReasonCode.ProviderLimitReached, "A provider limit is full, so no call was made.", false, a.RetryAfter == TimeSpan.MaxValue ? null : a.RetryAfter);
    }
}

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
public sealed class UsageMeter(IClock clock) : IUsageMeter, IProviderLimiter
{
    readonly object gate = new();
    readonly Dictionary<DateOnly, UsageDay> days = [];
    readonly SlidingWindow speechRequestsMinute = new(TimeSpan.FromMinutes(1)), speechAudioHour = new(TimeSpan.FromHours(1));
    readonly SlidingWindow textRequestsMinute = new(TimeSpan.FromMinutes(1)), textTokensMinute = new(TimeSpan.FromMinutes(1));
    DateOnly admittedDay;
    int admittedSpeechToday;
    public event Action? Changed;

    /// <summary>The longest a full window is awaited. A slot that frees later than this is denied instead (speech falls back or fails, text skips).</summary>
    public TimeSpan MaxAdmissionWait { get; init; } = TimeSpan.FromSeconds(8);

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

    // ---- Provider limits: sliding windows, in memory only (a restart forgets the minute and hour windows; the daily counts persist). ----

    public Task<LimitAdmission> AdmitSpeechAsync(double audioSeconds, UsageCaps caps, CancellationToken ct) =>
        AdmitAsync(now =>
        {
            var worst = Worst(
                (LimitWindowId.SpeechRequestsPerMinute, speechRequestsMinute.WaitFor(now, 1, caps.SpeechRequestsPerMinute)),
                (LimitWindowId.SpeechAudioSecondsPerHour, speechAudioHour.WaitFor(now, Math.Max(0, audioSeconds), caps.SpeechAudioSecondsPerHour)),
                (LimitWindowId.SpeechRequestsPerDay, caps.SpeechRequestsPerDay > 0 && SpeechRequestsToday(now) + 1 > caps.SpeechRequestsPerDay ? UntilNextUtcDay(now) : TimeSpan.Zero));
            if (worst.Wait > TimeSpan.Zero) return worst;
            speechRequestsMinute.Add(now, 1);
            speechAudioHour.Add(now, Math.Max(0, audioSeconds));
            admittedSpeechToday = SpeechRequestsToday(now) + 1;
            admittedDay = DateOnly.FromDateTime(now.UtcDateTime);
            return worst;
        }, ct);

    public Task<LimitAdmission> AdmitTextAsync(long estimatedTokens, UsageCaps caps, CancellationToken ct) =>
        AdmitAsync(now =>
        {
            double tokens = Math.Max(0, estimatedTokens);
            var worst = Worst(
                (LimitWindowId.TextRequestsPerMinute, textRequestsMinute.WaitFor(now, 1, caps.TextRequestsPerMinute)),
                (LimitWindowId.TextTokensPerMinute, textTokensMinute.WaitFor(now, tokens, caps.TextTokensPerMinute)));
            if (worst.Wait > TimeSpan.Zero) return worst;
            // Tokens are counted when the call is admitted, not after: the estimate is what a following call must be able to see.
            textRequestsMinute.Add(now, 1);
            textTokensMinute.Add(now, tokens);
            return worst;
        }, ct);

    public ProviderCapacity Capacity(UsageCaps caps)
    {
        lock (gate)
        {
            var now = clock.UtcNow;
            var day = DateOnly.FromDateTime(now.UtcDateTime);
            var d = days.TryGetValue(day, out var x) ? x : new(day, 0, 0, 0, 0, 0, 0);
            double toMidnight = UntilNextUtcDay(now).TotalSeconds;
            LimitWindowStatus Daily(LimitWindowId id, double used, double limit) => new(id, used, Math.Max(0, limit), limit > 0 && used >= limit ? toMidnight : 0);
            LimitWindowStatus Rolling(LimitWindowId id, SlidingWindow w, double limit) =>
                new(id, w.Used(now), Math.Max(0, limit), w.SecondsUntilAnyFree(now, limit));
            return new(now,
            [
                Rolling(LimitWindowId.SpeechRequestsPerMinute, speechRequestsMinute, caps.SpeechRequestsPerMinute),
                Daily(LimitWindowId.SpeechRequestsPerDay, SpeechRequestsToday(now), caps.SpeechRequestsPerDay),
                Rolling(LimitWindowId.SpeechAudioSecondsPerHour, speechAudioHour, caps.SpeechAudioSecondsPerHour),
                Daily(LimitWindowId.SpeechAudioSecondsPerDay, d.AudioSeconds, caps.AudioSecondsPerDay),
                Rolling(LimitWindowId.TextRequestsPerMinute, textRequestsMinute, caps.TextRequestsPerMinute),
                Daily(LimitWindowId.TextRequestsPerDay, d.TextRequests, caps.TextRequestsPerDay),
                Rolling(LimitWindowId.TextTokensPerMinute, textTokensMinute, caps.TextTokensPerMinute),
                Daily(LimitWindowId.TextTokensPerDay, d.InputTokens + d.OutputTokens, caps.TextTokensPerDay)
            ]);
        }
    }

    /// <summary>Speech requests today: the larger of the persisted successes and the in-memory admitted calls (a failed attempt still used a request).</summary>
    int SpeechRequestsToday(DateTimeOffset now)
    {
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        int persisted = days.TryGetValue(day, out var d) ? d.SpeechRequests : 0;
        return Math.Max(persisted, admittedDay == day ? admittedSpeechToday : 0);
    }

    static TimeSpan UntilNextUtcDay(DateTimeOffset now) => now.UtcDateTime.Date.AddDays(1) - now.UtcDateTime;

    static (LimitWindowId? Block, TimeSpan Wait) Worst(params (LimitWindowId Id, TimeSpan Wait)[] waits)
    {
        var best = ((LimitWindowId?)null, TimeSpan.Zero);
        foreach (var (id, wait) in waits) if (wait > best.Item2) best = (id, wait);
        return best;
    }

    /// <summary>
    /// Evaluates and (when it fits) records an admission under the lock, awaiting outside it. A wait is taken only while the remaining budget
    /// covers it, so the loop always ends; the delay goes through the injected clock, so tests never depend on real time.
    /// </summary>
    async Task<LimitAdmission> AdmitAsync(Func<DateTimeOffset, (LimitWindowId? Block, TimeSpan Wait)> tryAdmit, CancellationToken ct)
    {
        var budget = MaxAdmissionWait;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            (LimitWindowId? Block, TimeSpan Wait) r;
            lock (gate) r = tryAdmit(clock.UtcNow);
            if (r.Wait <= TimeSpan.Zero) return LimitAdmission.Yes;
            if (r.Wait > budget) return new(false, r.Block, r.Wait);
            var wait = r.Wait < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : r.Wait;
            await clock.Delay(wait, ct);
            budget -= wait;
        }
    }
}

/// <summary>Amounts (requests, tokens or audio seconds) recorded with their time, counted while they are inside the rolling window.</summary>
sealed class SlidingWindow(TimeSpan window)
{
    readonly List<(DateTimeOffset At, double Amount)> entries = [];

    void Prune(DateTimeOffset now)
    {
        // An entry stamped in the future (the clock went back) is treated as now, so it can never block for longer than one window.
        for (int i = 0; i < entries.Count; i++) if (entries[i].At > now) entries[i] = (now, entries[i].Amount);
        entries.RemoveAll(e => e.At <= now - window);
    }

    public double Used(DateTimeOffset now) { Prune(now); return entries.Sum(e => e.Amount); }

    public void Add(DateTimeOffset now, double amount) { Prune(now); entries.Add((now, amount)); }

    /// <summary>How long until <paramref name="amount"/> fits under <paramref name="limit"/>. Zero when it fits or the limit is off; maximum when it can never fit.</summary>
    public TimeSpan WaitFor(DateTimeOffset now, double amount, double limit)
    {
        if (limit <= 0) return TimeSpan.Zero;
        Prune(now);
        double used = entries.Sum(e => e.Amount);
        if (used + amount <= limit + 1e-9) return TimeSpan.Zero;
        if (amount > limit) return TimeSpan.MaxValue;
        foreach (var e in entries.OrderBy(x => x.At))
        {
            used -= e.Amount;
            if (used + amount <= limit + 1e-9) return e.At + window - now;
        }
        return TimeSpan.MaxValue;
    }

    /// <summary>Seconds until the oldest entry leaves the window, when the window is full; zero when it is not.</summary>
    public double SecondsUntilAnyFree(DateTimeOffset now, double limit)
    {
        if (limit <= 0) return 0;
        Prune(now);
        if (entries.Sum(e => e.Amount) < limit - 1e-9 || entries.Count == 0) return 0;
        return Math.Max(0, (entries.Min(e => e.At) + window - now).TotalSeconds);
    }
}
