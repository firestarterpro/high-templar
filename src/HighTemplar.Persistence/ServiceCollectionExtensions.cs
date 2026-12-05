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
        services.TryAddSingleton<ISettingsSource>(sp => sp.GetRequiredService<ProtectedSettingsStore>());
        services.TryAddSingleton<IProviderSettings>(sp => sp.GetRequiredService<ProtectedSettingsStore>());
        services.TryAddSingleton<ISettingsWriter>(sp => sp.GetRequiredService<ProtectedSettingsStore>());
        services.TryAddSingleton(sp => new ProtectedTranscriptStore(
            new ProtectedFile(sp.GetRequiredService<HighTemplarPaths>().Transcripts, sp.GetRequiredService<IBlobProtector>()), sp.GetRequiredService<IClock>()));
        services.TryAddSingleton<ITranscriptStore>(sp => sp.GetRequiredService<ProtectedTranscriptStore>());
        services.TryAddSingleton<IDiagnostics>(sp => new JsonLinesDiagnostics(sp.GetRequiredService<HighTemplarPaths>().Logs, sp.GetRequiredService<IClock>()));
        services.TryAddSingleton(sp => new PrototypeStateMigrator(sp.GetRequiredService<IBlobProtector>(), sp.GetRequiredService<HighTemplarPaths>(),
            HighTemplarPaths.PrototypeStatePath(), sp.GetRequiredService<IClock>()));
        return services;
    }

    static IBlobProtector CreateDpapi() =>
        OperatingSystem.IsWindows() ? new DpapiBlobProtector() : throw new PlatformNotSupportedException("Protected state requires Windows DPAPI.");
}
