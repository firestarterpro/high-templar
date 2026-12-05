using HighTemplar.Application.Providers;
using HighTemplar.Engine;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HighTemplar.Application;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the engine, use cases and providers. The host must also register what Phase 4 implements
    /// (<see cref="IAudioSource"/>, <see cref="ITargetService"/>, <see cref="IInsertionService"/>) and persistence
    /// (<c>AddHighTemplarPersistence</c>), plus <see cref="IProviderSettings"/>/<see cref="ISettingsSource"/>/<see cref="ISettingsWriter"/>.
    /// </summary>
    public static IServiceCollection AddHighTemplarApplication(this IServiceCollection services, string? offlineFolder = null)
    {
        services.TryAddSingleton<IClock, SystemClock>();
        services.TryAddSingleton(sp => new RetryPolicy(sp.GetRequiredService<IClock>()));
        services.TryAddSingleton<IModeResolver>(sp => new DefaultModeResolver(sp.GetService<PreferenceBook>()));
        services.TryAddSingleton<RecentTranscripts>();
        services.TryAddSingleton<IProcessRunner, SystemProcessRunner>();
        services.AddHttpClient<GroqTranscriptionProvider>();
        services.AddHttpClient<GroqTransformProvider>();
        services.TryAddSingleton(sp => new OfflineWhisperProvider(offlineFolder ?? Path.Combine(AppContext.BaseDirectory, "Offline"), sp.GetRequiredService<IProcessRunner>()));
        services.TryAddSingleton<ITranscriptionProvider, RoutingTranscriptionProvider>();
        services.TryAddSingleton<ITransformProvider>(sp => sp.GetRequiredService<GroqTransformProvider>());
        services.TryAddSingleton<DictationCoordinator>();
        services.TryAddSingleton<DictationService>();
        services.TryAddSingleton<TranscriptUseCases>();
        return services;
    }
}
