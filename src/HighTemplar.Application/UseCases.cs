using HighTemplar.Engine;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HighTemplar.Application;

/// <summary>Tap / hands-free: first call starts, second call stops.</summary>
public sealed class StartStopUseCase(DictationCoordinator coordinator, IDictationSettings settings)
{
    public async Task<Outcome> ToggleAsync(RecordingStyle style = RecordingStyle.Tap, CancellationToken ct = default)
    {
        if (coordinator.IsActive)
        {
            var r = await coordinator.StopAsync();
            return r.FinalState == DictationState.Failed ? Outcome.Fail(r.Reason) : Outcome.Success;
        }
        return await coordinator.StartAsync(style, ct: ct);
    }
}

public sealed class HoldStartUseCase(DictationCoordinator coordinator)
{
    public Task<Outcome> ExecuteAsync(CancellationToken ct = default) => coordinator.StartAsync(RecordingStyle.HoldToTalk, ct: ct);
}

public sealed class HoldStopUseCase(DictationCoordinator coordinator)
{
    public async Task<Outcome> ExecuteAsync()
    {
        if (!coordinator.IsActive) return Outcome.Fail(ReasonCode.NotActive);
        var r = await coordinator.StopAsync();
        return r.FinalState == DictationState.Failed ? Outcome.Fail(r.Reason) : Outcome.Success;
    }
}

public sealed class SelectRecentUseCase(IRecentTranscripts recent)
{
    public Task<Transcript?> ExecuteAsync(Guid id, CancellationToken ct = default) => recent.SelectAsync(id, ct);
    /// <summary>Slots are 1 to 3, newest first.</summary>
    public async Task<Transcript?> BySlotAsync(int slot, CancellationToken ct = default)
    {
        var list = await recent.GetLastThreeAsync(ct);
        return slot >= 1 && slot <= list.Count ? await recent.SelectAsync(list[slot - 1].Id, ct) : null;
    }
}

public sealed class ChangeModeUseCase(IRecentTranscripts recent, IDictationSettings settings)
{
    public Task<Transcript?> ForTranscriptAsync(Guid id, DictationMode mode, CancellationToken ct = default) => recent.ChangeModeAsync(id, mode, ct);
    public void SetDefault(DictationMode mode)
    {
        if (settings is InMemoryDictationSettings m) m.Current = m.Current with { Mode = mode };
    }
}

public sealed class RetransformUseCase(IRecentTranscripts recent)
{
    public Task<Transcript?> ExecuteAsync(Guid id, DictationMode? mode = null, CancellationToken ct = default) => recent.RetransformAsync(id, mode, ct);
}

public sealed class CopyTranscriptUseCase(ITranscriptStore store, IClipboardService clipboard)
{
    public async Task<Outcome> ExecuteAsync(Guid id, bool raw = false, CancellationToken ct = default)
    {
        var t = await store.GetAsync(id, ct);
        if (t is null) return Outcome.Fail(ReasonCode.NotActive, "Transcript not found.");
        try
        {
            await clipboard.SetTextAsync(raw ? t.RawText : t.BestText, false, ct);
            await store.SaveAsync(t with { Status = TranscriptStatus.Copied }, ct);
            return Outcome.Success;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return Outcome.Fail(ReasonCode.ClipboardUnavailable); }
    }
}

/// <summary>Insert again: captures the current destination (Phase 4 tracker returns the last external target
/// when a High Templar surface is frontmost) and runs the shared insertion pipeline.</summary>
public sealed class InsertTranscriptUseCase(ITranscriptStore store, ITargetTracker targets, InsertionPipeline pipeline, IDictationSettings settings)
{
    public async Task<InsertionOutcome> ExecuteAsync(Guid id, bool raw = false, CancellationToken ct = default)
    {
        var t = await store.GetAsync(id, ct);
        if (t is null) return new(InsertionStatus.Failed, ReasonCode.InternalError, InsertionStrategy.Manual, "Transcript not found.");
        var start = await targets.CaptureAsync(ct);
        var outcome = await pipeline.InsertAsync(t.Id, raw ? t.RawText : t.BestText, start, settings.Current.ClipboardPolicy, false, ct);
        t = t with
        {
            Status = outcome.Status switch
            {
                InsertionStatus.Inserted => TranscriptStatus.Inserted,
                InsertionStatus.Copied => TranscriptStatus.Copied,
                _ => TranscriptStatus.InsertFailed
            },
            Reason = outcome.Reason
        };
        await store.SaveAsync(t, ct);
        return outcome;
    }
}

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the framework-independent core. The host must also register: IAudioCapture, ITargetTracker,
    /// IInsertionService, IClipboardService, ITranscriptionProvider, ITransformProvider, ITranscriptStore (and
    /// optionally IDiagnostics, IClock, IDictationSettings which have defaults here).
    /// </summary>
    public static IServiceCollection AddHighTemplarCore(this IServiceCollection services, DictationOptions? options = null)
    {
        services.TryAddSingleton<IClock, SystemClock>();
        services.TryAddSingleton<IDiagnostics, NullDiagnostics>();
        services.TryAddSingleton<IDictationSettings>(_ => new InMemoryDictationSettings(options));
        services.TryAddSingleton(sp => new InsertionPipeline(
            sp.GetRequiredService<ITargetTracker>(), sp.GetRequiredService<IInsertionService>(),
            sp.GetRequiredService<IClipboardService>(), sp.GetRequiredService<IClock>(), sp.GetRequiredService<IDiagnostics>()));
        services.TryAddSingleton<IRecentTranscripts>(sp => new RecentTranscripts(
            sp.GetRequiredService<ITranscriptStore>(), sp.GetRequiredService<ITransformProvider>(),
            sp.GetRequiredService<IClock>(), sp.GetRequiredService<IDictationSettings>(), sp.GetRequiredService<IDiagnostics>()));
        services.TryAddSingleton(sp => new DictationCoordinator(
            sp.GetRequiredService<IAudioCapture>(), sp.GetRequiredService<ITargetTracker>(),
            sp.GetRequiredService<ITranscriptionProvider>(), sp.GetRequiredService<ITransformProvider>(),
            sp.GetRequiredService<ITranscriptStore>(), sp.GetRequiredService<InsertionPipeline>(),
            sp.GetRequiredService<IClipboardService>(), sp.GetRequiredService<IDictationSettings>(),
            sp.GetRequiredService<IClock>(), sp.GetRequiredService<IDiagnostics>()));
        services.AddTransient<StartStopUseCase>();
        services.AddTransient<HoldStartUseCase>();
        services.AddTransient<HoldStopUseCase>();
        services.AddTransient<SelectRecentUseCase>();
        services.AddTransient<ChangeModeUseCase>();
        services.AddTransient<RetransformUseCase>();
        services.AddTransient<CopyTranscriptUseCase>();
        services.AddTransient<InsertTranscriptUseCase>();
        return services;
    }
}
