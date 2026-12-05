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
        services.TryAddSingleton<IModeResolver>(sp => new DefaultModeResolver(sp.GetRequiredService<PreferenceBook>()));
        services.TryAddSingleton<RecentTranscripts>();
        services.TryAddSingleton<IProcessRunner, SystemProcessRunner>();
        // Both providers are held by singletons for the life of the process, so the factory's handler rotation never reaches them.
        // A bounded pooled-connection lifetime is what makes DNS changes on api.groq.com take effect on a long-running app.
        services.AddHttpClient<GroqTranscriptionProvider>().ConfigurePrimaryHttpMessageHandler(CreateLongLivedHandler);
        services.AddHttpClient<GroqTransformProvider>().ConfigurePrimaryHttpMessageHandler(CreateLongLivedHandler);
        services.TryAddSingleton(sp => new OfflineWhisperProvider(offlineFolder ?? Path.Combine(AppContext.BaseDirectory, "Offline"), sp.GetRequiredService<IProcessRunner>()));
        services.TryAddSingleton<ITranscriptionProvider, RoutingTranscriptionProvider>();
        services.TryAddSingleton<ITransformProvider>(sp => sp.GetRequiredService<GroqTransformProvider>());
        services.TryAddSingleton<IOfflineTranscriber>(sp => sp.GetRequiredService<OfflineWhisperProvider>());
        services.TryAddSingleton<IGlossarySource, EmptyGlossarySource>();
        services.TryAddSingleton<UsageMeter>(sp => new UsageMeter(sp.GetRequiredService<IClock>()));
        services.TryAddSingleton<IUsageMeter>(sp => sp.GetRequiredService<UsageMeter>());
        services.TryAddSingleton(sp => new ModePipeline(sp.GetRequiredService<ITransformProvider>(), sp.GetRequiredService<RetryPolicy>(),
            sp.GetRequiredService<IGlossarySource>(), sp.GetRequiredService<IUsageMeter>(), sp.GetRequiredService<IClock>(),
            sp.GetService<IClipboardReader>(), sp.GetRequiredService<PreferenceBook>()));
        services.TryAddSingleton(sp => new DictationCoordinator(sp.GetRequiredService<IAudioSource>(), sp.GetRequiredService<ITranscriptionProvider>(),
            sp.GetRequiredService<ModePipeline>(), sp.GetRequiredService<ITranscriptStore>(), sp.GetRequiredService<ITargetService>(),
            sp.GetRequiredService<IInsertionService>(), sp.GetRequiredService<ISettingsSource>(), sp.GetRequiredService<IModeResolver>(),
            sp.GetRequiredService<IDiagnostics>(), sp.GetRequiredService<IClock>(), sp.GetRequiredService<RetryPolicy>(),
            sp.GetRequiredService<IUsageMeter>(), sp.GetRequiredService<IOfflineTranscriber>()) { TransactionLog = sp.GetRequiredService<IInsertionTransactionLog>() });
        services.TryAddSingleton<IInsertionTransactionLog>(_ => new InsertionTransactionLog());
        services.TryAddSingleton<DictationService>();
        services.TryAddSingleton<TranscriptUseCases>();
        return services;
    }

    /// <summary>Pooled connections are recycled at least every two minutes. Public so the composition test can check it.</summary>
    public static readonly TimeSpan HandlerConnectionLifetime = TimeSpan.FromMinutes(2);

    /// <summary>
    /// UseCookies is off because IHttpClientFactory's own default handler has it off and a bare SocketsHttpHandler turns it on: with the
    /// providers held for the whole process, a Set-Cookie from the API host or its CDN would otherwise be kept and replayed on every request.
    /// </summary>
    static HttpMessageHandler CreateLongLivedHandler() => new SocketsHttpHandler { PooledConnectionLifetime = HandlerConnectionLifetime, UseCookies = false };
}
