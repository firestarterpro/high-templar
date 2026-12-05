using HighTemplar.Application;
using HighTemplar.Engine;
using HighTemplar.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace HighTemplar.ViewModels;

public static class ShellCompositionExtensions
{
    /// <summary>
    /// The view-model and adapter layer of the real app. It lives here, not in the WinUI project, so the production container
    /// (persistence + application + Windows services + this) can be built and resolved in tests. Add persistence, application and Windows first.
    /// </summary>
    public static IServiceCollection AddHighTemplarShell(this IServiceCollection services, Func<string, bool> isValidKey)
    {
        services.AddSingleton<IDictationControl>(sp => new DictationControlAdapter(sp.GetRequiredService<DictationService>()));
        services.AddSingleton<ITakeActions>(sp => new TakeActionsAdapter(sp.GetRequiredService<TranscriptUseCases>()));
        services.AddSingleton<ISettingsEditor>(sp => new SettingsEditorAdapter(sp.GetRequiredService<ProtectedSettingsStore>()));
        services.AddSingleton<CommandCenterViewModel>();
        services.AddSingleton<PaletteViewModel>();
        services.AddSingleton(sp => new SettingsViewModel(sp.GetRequiredService<ISettingsEditor>(), isValidKey));
        services.AddSingleton<IDiagnosticsSource>(sp => new DiagnosticsSourceAdapter(sp.GetRequiredService<DiagnosticsReader>()));
        services.AddSingleton<DiagnosticsViewModel>();
        services.AddSingleton<IRecoveryTransactions>(sp => new RecoveryTransactionsAdapter(sp.GetRequiredService<IInsertionTransactionLog>(), sp.GetRequiredService<IInsertionService>()));
        services.AddSingleton(sp => new RecoveryViewModel(sp.GetRequiredService<ITakeActions>(), sp.GetRequiredService<IRecoveryTransactions>()));
        services.AddSingleton<TrayViewModel>();
        return services;
    }
}
