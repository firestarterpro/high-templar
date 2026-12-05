using System.Net.Http;

namespace HighTemplar.Engine;

public sealed record RetryOptions
{
    public int MaxAttempts { get; init; } = 3;
    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromMilliseconds(400);
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(4);
    /// <summary>
    /// A "not before" time beyond this is a closed window, not a blip, and the call is not retried. Separate from <see cref="MaxDelay"/>:
    /// a Retry-After between the two is still waited (clamped to <see cref="MaxDelay"/>) and retried, as it always was.
    /// </summary>
    public TimeSpan GiveUpAfter { get; init; } = TimeSpan.FromSeconds(20);
}

public sealed record RetryOutcome<T>(bool Ok, T? Value, ReasonCode Reason, string Message, int Attempts)
{
    public int Retries => Math.Max(0, Attempts - 1);
}

/// <summary>Bounded, classified retry for provider calls. Only transient failures are retried; cancellation is never swallowed.</summary>
public sealed class RetryPolicy(IClock clock, RetryOptions? options = null)
{
    readonly RetryOptions options = options ?? new();

    public static ProviderException Classify(Exception error, CancellationToken ct) => error switch
    {
        ProviderException p => p,
        HttpRequestException h => ProviderErrors.Network(h),
        TimeoutException => ProviderErrors.Timeout(),
        OperationCanceledException when !ct.IsCancellationRequested => ProviderErrors.Timeout(),
        _ => new ProviderException(ReasonCode.ProviderBadResponse, "Provider failed unexpectedly.", false, null, error)
    };

    public async Task<RetryOutcome<T>> ExecuteAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct)
    {
        ProviderException? last = null;
        for (int attempt = 1; attempt <= Math.Max(1, options.MaxAttempts); attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return new(true, await operation(ct), ReasonCode.None, "", attempt);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                last = Classify(error, ct);
                if (!last.Transient || attempt == options.MaxAttempts)
                    return new(false, default, last.Reason, last.Message, attempt);
                // "Not before X" far beyond what this policy will wait is a closed window, not a blip: waiting the clamped maximum and trying
                // again would only hit the same limit twice more. Give the caller the failure now (it can fall back or tell the owner).
                // A shorter one (a few seconds over MaxDelay) often clears within the retries, so it keeps the clamped wait.
                if (last.RetryAfter is { } after && after > options.GiveUpAfter)
                    return new(false, default, last.Reason, last.Message, attempt);
                await clock.Delay(DelayFor(attempt, last), ct);
            }
        }
        return new(false, default, last?.Reason ?? ReasonCode.ProviderBadResponse, last?.Message ?? "", options.MaxAttempts);
    }

    TimeSpan DelayFor(int attempt, ProviderException error)
    {
        var backoff = TimeSpan.FromTicks(options.BaseDelay.Ticks << Math.Min(attempt - 1, 10));
        var wanted = error.RetryAfter is { } after && after > backoff ? after : backoff;
        return wanted > options.MaxDelay ? options.MaxDelay : wanted;
    }
}
