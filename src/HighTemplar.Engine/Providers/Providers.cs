namespace HighTemplar.Engine;

public sealed record TranscriptionRequest(byte[] Wav, IReadOnlyList<string> Vocabulary);
public sealed record TransformRequest(string RawText, DictationMode Mode, IReadOnlyList<string> Hints);

public interface ITranscriptionProvider
{
    string Name { get; }
    Task<string> TranscribeAsync(TranscriptionRequest request, CancellationToken ct);
}

public interface ITransformProvider
{
    string Name { get; }
    Task<string> TransformAsync(TransformRequest request, CancellationToken ct);
}

/// <summary>Thrown by providers; carries classification so retry policy can tell transient from permanent.</summary>
public sealed class ProviderException(ReasonCode reason, bool transient, string? message = null, Exception? inner = null)
    : Exception(message ?? Reasons.Describe(reason), inner)
{
    public ReasonCode Reason { get; } = reason;
    public bool IsTransient { get; } = transient;
}

public sealed record RetryOptions(int MaxAttempts = 3, int BaseDelayMs = 250, double Factor = 2.0);
public sealed record RetryResult<T>(bool Ok, T? Value, int Attempts, ReasonCode Reason, bool WasTransient, string Message);

public static class RetryPolicy
{
    public static (ReasonCode Reason, bool Transient) Classify(Exception ex) => ex switch
    {
        ProviderException p => (p.Reason, p.IsTransient),
        HttpRequestException => (ReasonCode.ProviderUnavailable, true),
        TimeoutException => (ReasonCode.ProviderTimeout, true),
        OperationCanceledException => (ReasonCode.ProviderTimeout, true),
        _ => (ReasonCode.InternalError, false)
    };

    public static async Task<RetryResult<T>> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, RetryOptions options,
        IClock clock, CancellationToken ct)
    {
        int max = Math.Max(1, options.MaxAttempts);
        for (int attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return new(true, await action(ct), attempt, ReasonCode.None, false, "");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                var (reason, transient) = Classify(ex);
                if (!transient || attempt >= max)
                    return new(false, default, attempt, reason, transient, Reasons.Describe(reason));
                var delay = TimeSpan.FromMilliseconds(options.BaseDelayMs * Math.Pow(options.Factor, attempt - 1));
                await clock.DelayAsync(delay, ct);
            }
        }
    }
}
