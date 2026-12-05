namespace HighTemplar.Engine;

/// <summary>Typed result with a stable reason code plus a readable explanation.</summary>
public readonly record struct Result<T>(bool Ok, T? Value, ReasonCode Reason, string Message)
{
    public static Result<T> Success(T value) => new(true, value, ReasonCode.None, "");
    public static Result<T> Fail(ReasonCode reason, string message) => new(false, default, reason, message);
}

/// <summary>Raised by providers. <see cref="Transient"/> drives the bounded retry policy.</summary>
public sealed class ProviderException(ReasonCode reason, string message, bool transient, TimeSpan? retryAfter = null, Exception? inner = null)
    : Exception(message, inner)
{
    public ReasonCode Reason { get; } = reason;
    public bool Transient { get; } = transient;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

public static class ProviderErrors
{
    /// <summary>Classify an HTTP status. 429 and 5xx are transient; auth and other 4xx are not.</summary>
    public static ProviderException FromHttpStatus(int status, TimeSpan? retryAfter = null) => status switch
    {
        401 or 403 => new(ReasonCode.ProviderAuth, "Provider rejected the API key or model access.", false),
        402 => new(ReasonCode.ProviderRateLimited, "Provider balance or quota is exhausted (HTTP 402); not retried.", false),
        429 => new(ReasonCode.ProviderRateLimited, "Provider rate limit reached.", true, retryAfter),
        408 or 504 => new(ReasonCode.ProviderTimeout, $"Provider timed out (HTTP {status}).", true),
        >= 500 => new(ReasonCode.ProviderUnavailable, $"Provider is unavailable (HTTP {status}).", true),
        _ => new(ReasonCode.ProviderBadResponse, $"Provider returned HTTP {status}.", false)
    };

    public static ProviderException Timeout() => new(ReasonCode.ProviderTimeout, "Provider did not answer in time.", true);
    public static ProviderException Network(Exception inner) => new(ReasonCode.ProviderNetwork, "Could not reach the provider.", true, null, inner);
    public static ProviderException BadResponse(string message) => new(ReasonCode.ProviderBadResponse, message, false);
}
