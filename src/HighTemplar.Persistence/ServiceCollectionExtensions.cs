using HighTemplar.Engine;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HighTemplar.Persistence;

public static class ServiceCollectionExtensions
{
    /// <summary>Registers protected persistence. Pass <paramref name="root"/> and a protector in tests; production uses DPAPI.</summary>
    public static IServiceCollection AddHighTemplarPersistence(this IServiceCollection services, string? root = null, IBlobProtector? protector = null)
    {
        var paths = root is null ? HighTemplarPaths.ForCurrentUser() : new HighTemplarPaths(root);
        services.TryAddSingleton(paths);
        services.TryAddSingleton<IClock, SystemClock>();
        services.TryAddSingleton(protector ?? CreateDpapi());
        services.TryAddSingleton(sp => new ProtectedSettingsStore(new ProtectedFile(sp.GetRequiredService<HighTemplarPaths>().Settings, sp.GetRequiredService<IBlobProtector>())));
        // The learning book is built once from the persisted preferences (the migrated AppMode, Replacement and Formatting entries included).
        // It is a snapshot: nothing writes learned preferences back yet (Observe has no production caller; see the Pass 2 handoff).
        services.TryAddSingleton(sp =>
        {
            try
            {
                var persisted = sp.GetRequiredService<ProtectedSettingsStore>().Persisted;
                return new PreferenceBook(persisted.Preferences) { Learning = persisted.Learning };
            }
            catch (StateAccessException) { return new PreferenceBook(); } // an unreadable settings file is reported by the settings path itself
        });
        services.TryAddSingleton<ISettingsSource>(sp => sp.GetRequiredService<ProtectedSettingsStore>());
        services.TryAddSingleton<IProviderSettings>(sp => sp.GetRequiredService<ProtectedSettingsStore>());
        services.TryAddSingleton<ISettingsWriter>(sp => sp.GetRequiredService<ProtectedSettingsStore>());
        services.TryAddSingleton(sp => new ProtectedTranscriptStore(
            new ProtectedFile(sp.GetRequiredService<HighTemplarPaths>().Transcripts, sp.GetRequiredService<IBlobProtector>()), sp.GetRequiredService<IClock>()));
        services.TryAddSingleton<ITranscriptStore>(sp => sp.GetRequiredService<ProtectedTranscriptStore>());
        services.TryAddSingleton<ITranscriptHistoryStore>(sp => sp.GetRequiredService<ProtectedTranscriptStore>());
        services.TryAddSingleton(sp => new ProtectedGlossaryStore(new ProtectedFile(sp.GetRequiredService<HighTemplarPaths>().Glossary, sp.GetRequiredService<IBlobProtector>())));
        services.TryAddSingleton<IGlossarySource>(sp => sp.GetRequiredService<ProtectedGlossaryStore>());
        services.TryAddSingleton(sp => new ProtectedProjectCatalogStore(new ProtectedFile(sp.GetRequiredService<HighTemplarPaths>().Projects, sp.GetRequiredService<IBlobProtector>())));
        services.TryAddSingleton<IProjectCatalog>(sp => sp.GetRequiredService<ProtectedProjectCatalogStore>());
        services.TryAddSingleton(sp =>
        {
            var store = new JsonUsageStore(sp.GetRequiredService<HighTemplarPaths>().Usage);
            var meter = new UsageMeter(sp.GetRequiredService<IClock>());
            meter.Load(store.Load());
            meter.Changed += () => store.Save(meter.History);
            return meter;
        });
        services.TryAddSingleton<IUsageMeter>(sp => sp.GetRequiredService<UsageMeter>());
        services.TryAddSingleton(sp => new DiagnosticsReader(sp.GetRequiredService<HighTemplarPaths>().Logs));
        services.TryAddSingleton<IDiagnostics>(sp => new JsonLinesDiagnostics(sp.GetRequiredService<HighTemplarPaths>().Logs, sp.GetRequiredService<IClock>()));
        services.TryAddSingleton(sp => new PrototypeStateMigrator(sp.GetRequiredService<IBlobProtector>(), sp.GetRequiredService<HighTemplarPaths>(),
            HighTemplarPaths.PrototypeStatePath(), sp.GetRequiredService<IClock>()));
        return services;
    }

    static IBlobProtector CreateDpapi() =>
        OperatingSystem.IsWindows() ? new DpapiBlobProtector() : throw new PlatformNotSupportedException("Protected state requires Windows DPAPI.");
}
