using HighTemplar.Application;
using HighTemplar.Persistence;
using HighTemplar.ViewModels;
using HighTemplar.Windows;
using HighTemplar.Windows.Uia;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace HighTemplar.WinUI;

public partial class App : Microsoft.UI.Xaml.Application
{
    public static IServiceProvider Services { get; private set; } = default!;
    MainWindow? main;
    HudWindow? hud;
    GlobalHotkey? hotkey;

    public App() => InitializeComponent();

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Single instance: a second launch redirects to the first and exits.
        var instance = AppInstance.FindOrRegisterForKey("HighTemplar.Psionic.Storm");
        if (!instance.IsCurrent)
        {
            await instance.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs());
            Exit();
            return;
        }
        AppInstance.GetCurrent().Activated += (_, _) => main?.DispatcherQueue.TryEnqueue(() => main.Activate());

        var services = new ServiceCollection();
        services.AddHighTemplarPersistence();
        services.AddHighTemplarApplication();
        services.AddHighTemplarWindows(new FlaUiaProbe());
        services.AddSingleton<IDictationControl>(sp => new DictationControlAdapter(sp.GetRequiredService<DictationService>()));
        services.AddSingleton<ITakeActions>(sp => new TakeActionsAdapter(sp.GetRequiredService<TranscriptUseCases>()));
        services.AddSingleton<CommandCenterViewModel>();
        services.AddSingleton<PaletteViewModel>();
        Services = services.BuildServiceProvider();

        var vm = Services.GetRequiredService<CommandCenterViewModel>();
        main = new MainWindow(vm);
        hud = new HudWindow(vm.Hud);
        main.Activate();
        await vm.RefreshAsync();

        // Ctrl+Alt+Space toggles dictation. If the chord is taken, the Command Center says so instead of failing silently.
        hotkey = new GlobalHotkey(GlobalHotkey.ModControl | GlobalHotkey.ModAlt, 0x20);
        hotkey.Pressed += () => main.DispatcherQueue.TryEnqueue(async () => await vm.ToggleAsync());
        if (!await hotkey.Registered) vm.ReportStatus("Hotkey Ctrl+Alt+Space is in use by another app.");
    }
}
