using HighTemplar.Engine;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HighTemplar.Windows;

public static class WindowsServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Windows implementations of the engine's service interfaces. Pass a UIA probe (for example FlaUiaProbe from
    /// HighTemplar.Windows.Uia) so browser and WinUI password fields are detected; without one only classic Win32 password edits are.
    /// </summary>
    public static IServiceCollection AddHighTemplarWindows(this IServiceCollection services, IUiaProbe? uia = null)
    {
        services.TryAddSingleton<IAudioSource, WaveInAudioSource>();
        services.TryAddSingleton<ClipboardAccess>();
        services.TryAddSingleton<IClipboardReader>(sp => new ClipboardTextReader(sp.GetRequiredService<ClipboardAccess>()));
        services.TryAddSingleton<ITargetService>(_ => new WinTargetService(Environment.ProcessId, uia: uia));
        services.TryAddSingleton<IInsertionService>(sp => new WinInsertionService(sp.GetRequiredService<ITargetService>(), sp.GetRequiredService<ClipboardAccess>(), uia: uia as IUiaInserter));
        return services;
    }
}
