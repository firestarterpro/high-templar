namespace HighTemplar.Engine;

/// <summary>
/// Hands out a credential by logical name (for example "groq" or "gemini"). Spawning Pool and Arbiter implement this outside the
/// repo. The value is returned in memory only and must never be logged, persisted or put in diagnostics.
/// </summary>
public interface ICredentialProvider
{
    string Name { get; }
    Task<CredentialResult> GetAsync(string credentialName, CancellationToken ct);
}

public sealed class CredentialResult
{
    readonly string? value;
    CredentialResult(string? v, ReasonCode reason) { value = v; Reason = reason; }
    public ReasonCode Reason { get; }
    public bool Found => value is not null;
    public static CredentialResult Missing => new(null, ReasonCode.CredentialUnavailable);
    public static CredentialResult Of(string v) => new(v, ReasonCode.None);
    /// <summary>Use immediately; do not store.</summary>
    public string Reveal() => value ?? throw new InvalidOperationException("No credential.");
    public override string ToString() => Found ? "[credential]" : "[missing credential]";
}

/// <summary>Tries each provider in order. A provider that throws is treated as missing.</summary>
public sealed class CredentialChain(IEnumerable<ICredentialProvider> providers) : ICredentialProvider
{
    readonly IReadOnlyList<ICredentialProvider> list = providers.ToList();
    public string Name => "chain";

    public async Task<CredentialResult> GetAsync(string credentialName, CancellationToken ct)
    {
        foreach (var p in list)
        {
            try { var r = await p.GetAsync(credentialName, ct); if (r.Found) return r; }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { }
        }
        return CredentialResult.Missing;
    }
}

/// <summary>Reads credentials from environment variables named <c>prefix + NAME</c>. For local development only.</summary>
public sealed class EnvironmentCredentialProvider(string prefix = "HIGHTEMPLAR_", Func<string, string?>? read = null) : ICredentialProvider
{
    readonly Func<string, string?> get = read ?? Environment.GetEnvironmentVariable;
    public string Name => "environment";

    public Task<CredentialResult> GetAsync(string credentialName, CancellationToken ct)
    {
        string? v = get(prefix + credentialName.ToUpperInvariant().Replace('-', '_'));
        return Task.FromResult(string.IsNullOrWhiteSpace(v) ? CredentialResult.Missing : CredentialResult.Of(v));
    }
}

/// <summary>
/// Optional orchestration or routing layer (Dark Swarm). It chooses where a request goes; it never rewrites, filters or inspects
/// the owner's content beyond what the request already carries. Absent means requests go straight to the chosen provider.
/// </summary>
public interface IOrchestrationProvider
{
    string Name { get; }
    /// <summary>Candidate providers for a stage, best first. Return an empty list to keep the default order.</summary>
    IReadOnlyList<ProviderId> Route(OrchestrationStage stage, ProviderCapabilities? needs);
}

public enum OrchestrationStage { Transcribe, Transform, Research, ChunkEdit }

public sealed class DefaultOrchestration : IOrchestrationProvider
{
    public string Name => "default";
    public IReadOnlyList<ProviderId> Route(OrchestrationStage stage, ProviderCapabilities? needs) => [];
}

/// <summary>A usage record for provider cost tracking. Counts and cost estimates only: no text, no audio, no identifiers of content.</summary>
public sealed record UsageEvent(DateTimeOffset At, string Provider, string Operation, long InputUnits, long OutputUnits, double AudioSeconds,
    decimal EstimatedCostUsd, bool Metered, bool RateLimited, ReasonCode Reason = ReasonCode.None);

/// <summary>Observatory implements this. The existing <see cref="IUsageMeter"/> still enforces caps; this is the reporting side.</summary>
public interface IUsageReporter { void Report(UsageEvent usage); }

public sealed class NullUsageReporter : IUsageReporter { public void Report(UsageEvent usage) { } }

/// <summary>Fans a report out to several reporters; one failing never blocks another or the dictation path.</summary>
public sealed class CompositeUsageReporter(params IUsageReporter[] reporters) : IUsageReporter
{
    public void Report(UsageEvent usage)
    {
        foreach (var r in reporters) { try { r.Report(usage); } catch (Exception) { } }
    }
}

/// <summary>
/// Keeps counts in the local <see cref="IUsageMeter"/> and forwards to an external reporter, so caps and Observatory agree.
/// NOT WIRED in production, on purpose: <c>DictationCoordinator</c> and <c>ModePipeline</c> already record usage on the meter directly
/// (successful calls only). Registering this reporter as well would count every call twice and trip the caps at half the real usage.
/// Before wiring Observatory reporting, make this forward-only (no <c>meter.Record*</c> calls) or remove the direct recording.
/// </summary>
public sealed class MeteringUsageReporter(IUsageMeter meter, IUsageReporter? downstream = null) : IUsageReporter
{
    public void Report(UsageEvent u)
    {
        if (u.AudioSeconds > 0) meter.RecordSpeech(1, u.AudioSeconds, u.RateLimited);
        else meter.RecordText(1, u.InputUnits, u.OutputUnits, u.RateLimited);
        try { downstream?.Report(u); } catch (Exception) { }
    }
}
