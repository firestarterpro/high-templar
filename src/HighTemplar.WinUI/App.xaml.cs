using HighTemplar.Application;
using HighTemplar.Engine;
using HighTemplar.Persistence;
using HighTemplar.ViewModels;
using HighTemplar.Windows;
using HighTemplar.Windows.Uia;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using System.Security.Principal;

namespace HighTemplar.WinUI;

public partial class App : Microsoft.UI.Xaml.Application
{
    public static IServiceProvider Services { get; private set; } = default!;
    MainWindow? main;
    HudWindow? hud;
    PaletteWindow? palette;
    SettingsWindow? settingsWindow;
    RecoveryWindow? recovery;
    DiagnosticsWindow? diagnostics;
    GlobalHotkey? toggleKey, paletteKey;
    HoldToTalkController? hold;
    TrayIcon? tray;
    SurfacePipeServer? surface;
    CuePlayer? cues;
    bool quitRequested;
    DictationState lastState;

    public App() => InitializeComponent();

    /// <summary>Adapts DictationService hold start and stop (Result values are reported through the HUD state, not thrown).</summary>
    sealed class HoldAdapter(DictationService service) : IHoldDictation
    {
        public async Task HoldStartAsync() => await service.HoldStartAsync();
        public Task HoldStopAsync() => service.HoldStopAsync();
    }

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
        AppInstance.GetCurrent().Activated += (_, _) => main?.DispatcherQueue.TryEnqueue(ShowMain);

        var services = new ServiceCollection();
        services.AddHighTemplarPersistence();
        services.AddHighTemplarApplication();
        services.AddHighTemplarWindows(new FlaUiaProbe());
        services.AddSingleton<IDictationControl>(sp => new DictationControlAdapter(sp.GetRequiredService<DictationService>()));
        services.AddSingleton<ITakeActions>(sp => new TakeActionsAdapter(sp.GetRequiredService<TranscriptUseCases>()));
        services.AddSingleton<ISettingsEditor>(sp => new SettingsEditorAdapter(sp.GetRequiredService<ProtectedSettingsStore>()));
        services.AddSingleton<CommandCenterViewModel>();
        services.AddSingleton<PaletteViewModel>();
        services.AddSingleton(sp => new SettingsViewModel(sp.GetRequiredService<ISettingsEditor>(), k => KeyNames.TryParse(k, out _)));
        services.AddSingleton<IDiagnosticsSource>(sp => new DiagnosticsSourceAdapter(sp.GetRequiredService<DiagnosticsReader>()));
        services.AddSingleton<DiagnosticsViewModel>();
        services.AddSingleton<IRecoveryTransactions>(sp => new RecoveryTransactionsAdapter(sp.GetRequiredService<IInsertionTransactionLog>(), sp.GetRequiredService<IInsertionService>()));
        services.AddSingleton(sp => new RecoveryViewModel(sp.GetRequiredService<ITakeActions>(), sp.GetRequiredService<IRecoveryTransactions>()));
        services.AddSingleton<TrayViewModel>();
        Services = services.BuildServiceProvider();

        // One-time, read-only import of the prototype's protected state (key, history, preferences). It never touches the original file,
        // never overwrites existing 2.0 state, and leaves a marker so it runs once. A failure only produces a message.
        string startupNotice = "";
        try
        {
            var report = await Services.GetRequiredService<PrototypeStateMigrator>().MigrateAsync(
                Services.GetRequiredService<ProtectedSettingsStore>(), Services.GetRequiredService<ProtectedTranscriptStore>());
            if (report.Status == MigrationStatus.SourceUnreadable) startupNotice = report.Message;
        }
        catch (Exception e) { startupNotice = $"Could not import the old settings ({e.GetType().Name})."; }

        var vm = Services.GetRequiredService<CommandCenterViewModel>();
        var settings = Services.GetRequiredService<ISettingsSource>();
        var trayVm = Services.GetRequiredService<TrayViewModel>();
        main = new MainWindow(vm);
        hud = new HudWindow(vm.Hud);
        cues = new CuePlayer(Path.Combine(AppContext.BaseDirectory, "Assets"));
        vm.Attach();
        main.Activate();
        await vm.RefreshAsync();
        var persisted = Services.GetRequiredService<ProtectedSettingsStore>();
        if (!persisted.HasGroqKey && !persisted.Persisted.UseOffline)
            vm.ShowNotice("No Groq key is set. Open Settings, paste your key and Save, or dictation cannot transcribe.");
        else if (startupNotice.Length > 0) vm.ShowNotice(startupNotice);

        // Close-to-tray: the X hides the Command Center; only the tray's Quit exits.
        main.AppWindow.Closing += (_, e) =>
        {
            if (!trayVm.ShouldHideOnClose(quitRequested)) return;
            e.Cancel = true;
            main.AppWindow.Hide();
        };

        // Start and stop cues, driven by state changes so hotkey, hold and silence-stop all play them.
        Services.GetRequiredService<IDictationControl>().StateChanged += () =>
        {
            var now = Services.GetRequiredService<IDictationControl>().State;
            var was = lastState; lastState = now;
            if (!Services.GetRequiredService<ProtectedSettingsStore>().Persisted.Sounds) return;
            if (was == DictationState.Idle && now is DictationState.Arming or DictationState.Listening) cues?.PlayStart();
            else if (was is DictationState.Listening or DictationState.Segmenting && now is not (DictationState.Listening or DictationState.Segmenting)) cues?.PlayStop();
        };

        // Ctrl+Alt+Space toggles dictation, Ctrl+Alt+P opens the palette. A taken chord is reported, never silent.
        toggleKey = new GlobalHotkey(GlobalHotkey.ModControl | GlobalHotkey.ModAlt, 0x20);
        toggleKey.Pressed += () => main.DispatcherQueue.TryEnqueue(async () => await vm.ToggleAsync());
        if (!await toggleKey.Registered) vm.ReportStatus("Hotkey Ctrl+Alt+Space is in use by another app.");
        paletteKey = new GlobalHotkey(GlobalHotkey.ModControl | GlobalHotkey.ModAlt, 0x50);
        paletteKey.Pressed += () => main.DispatcherQueue.TryEnqueue(ShowPalette);
        if (!await paletteKey.Registered) vm.ReportStatus("Hotkey Ctrl+Alt+P is in use by another app.");

        var paletteVm = Services.GetRequiredService<PaletteViewModel>();
        paletteVm.Navigate += action => main.DispatcherQueue.TryEnqueue(() => { if (action == "settings") ShowSettings(); else if (action == "diagnostics") ShowDiagnostics(); else ShowRecovery(); });

        // Hold-to-talk: active only while the Recording style setting is Hold. The key comes from the stored shortcut (default F9)
        // and is rebound whenever Settings saves.
        BindHold(vm, settings);
        Services.GetRequiredService<SettingsViewModel>().Saved += () => main.DispatcherQueue.TryEnqueue(() => BindHold(vm, settings));

        // Tray: menu ids are positions in the current menu, resolved back to commands here.
        tray = new TrayIcon("High Templar: Psionic Storm", Path.Combine(AppContext.BaseDirectory, "Assets", "templar.ico"),
            () => trayVm.BuildMenu().Select((m, i) => new TrayEntry(i + 1, m.Title, m.Enabled)).ToList());
        tray.Opened += () => main.DispatcherQueue.TryEnqueue(ShowMain);
        tray.CommandChosen += id => main.DispatcherQueue.TryEnqueue(async () =>
        {
            var menu = trayVm.BuildMenu();
            if (id < 1 || id > menu.Count) return;
            switch (menu[id - 1].Command)
            {
                case "toggle": await vm.ToggleAsync(); break;
                case "cancel": await vm.CancelAsync(); break;
                case "palette": ShowPalette(); break;
                case "open": ShowMain(); break;
                case "recovery": ShowRecovery(); break;
                case "settings": ShowSettings(); break;
                case "diagnostics": ShowDiagnostics(); break;
                case "quit": Quit(); break;
            }
        });

        StartSurface();
    }

    /// <summary>Logi Cool J surface endpoint (contract docs/contracts/logi-surface-v1.md): current-user pipe, views and intents only.</summary>
    void StartSurface()
    {
        try
        {
            var dictation = Services.GetRequiredService<DictationService>();
            var host = new SurfaceHostAdapter(dictation, Services.GetRequiredService<RecentTranscripts>(), Services.GetRequiredService<ITranscriptStore>(),
                Services.GetRequiredService<IUsageMeter>(), Services.GetRequiredService<ISettingsSource>(), Services.GetRequiredService<IInsertionService>(),
                Services.GetRequiredService<ITargetService>(), Services.GetRequiredService<IClock>(),
                _ => main!.DispatcherQueue.TryEnqueue(ShowMain), () => ShowLogsFolder());
            var editor = new TransformChunkEditor(Services.GetRequiredService<ITransformProvider>(), Services.GetRequiredService<IClock>());
            string sid = WindowsIdentity.GetCurrent().User!.Value;
            surface = new SurfacePipeServer(SurfacePipeServer.NameFor(sid), () => new SurfaceEndpoint(host, editor), SurfaceTrace);
            surface.Start();
            host.Changed += () => { _ = Task.Run(async () => { try { await surface.NotifyChangedAsync(); } catch (Exception) { } }); };
            dictation.TakeCompleted += take =>
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        if (TakeNotices.Describe(take) is { } text) await surface.PublishToastAsync(text, take.Outcome is TakeOutcome.Failed ? "error" : "warn");
                        if (take.Outcome is TakeOutcome.Failed) await surface.PublishFailureAsync(SurfaceCodes.Of(take.Reason));
                    }
                    catch (Exception) { }
                });
            };
        }
        catch (Exception e)
        {
            // The surface is optional; dictation must still start. Keep the reason (type and message only) where Diagnostics can find it.
            try { File.WriteAllText(Path.Combine(HighTemplarPaths.ForCurrentUser().Logs, "surface-start-error.txt"), $"{DateTimeOffset.Now:O} {e.GetType().Name}: {e.Message}"); } catch (Exception) { }
        }
    }

    /// <summary>Surface trace: message kind, name, size and timing only, never bodies (contract section 3). Kept next to the diagnostics log.</summary>
    static void SurfaceTrace(string line)
    {
        try { File.AppendAllText(Path.Combine(HighTemplarPaths.ForCurrentUser().Logs, "surface-trace.log"), $"{DateTimeOffset.Now:HH:mm:ss.fff} {line}{Environment.NewLine}"); } catch (Exception) { }
    }

    static void ShowLogsFolder()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(HighTemplarPaths.ForCurrentUser().Logs) { UseShellExecute = true }); }
        catch (Exception) { }
    }

    void BindHold(CommandCenterViewModel vm, ISettingsSource settings)
    {
        hold?.Dispose(); hold = null;
        string shortcut = Services.GetRequiredService<ProtectedSettingsStore>().Persisted.Shortcut;
        if (!KeyNames.TryParse(shortcut, out int vk)) { vm.ReportStatus($"Hold-to-talk key '{shortcut}' is not recognised; change it in Settings."); return; }
        hold = new HoldToTalkController(new HoldKeyWatcher(vk), new HoldAdapter(Services.GetRequiredService<DictationService>()),
            () => settings.Current.Style == RecordingStyle.Hold);
        hold.Start();
    }

    void ShowDiagnostics()
    {
        if (diagnostics is null) { diagnostics = new DiagnosticsWindow(Services.GetRequiredService<DiagnosticsViewModel>()); diagnostics.Closed += (_, _) => diagnostics = null; }
        else diagnostics.Reload();
        diagnostics.Activate();
    }

    void ShowMain() { main!.AppWindow.Show(); main.Activate(); }

    void ShowPalette()
    {
        palette ??= new PaletteWindow(Services.GetRequiredService<PaletteViewModel>());
        palette.Reset();
        palette.Activate();
    }

    void ShowSettings()
    {
        if (settingsWindow is null) { settingsWindow = new SettingsWindow(Services.GetRequiredService<SettingsViewModel>()); settingsWindow.Closed += (_, _) => settingsWindow = null; }
        else settingsWindow.Reload();
        settingsWindow.Activate();
    }

    async void ShowRecovery()
    {
        if (recovery is null) { recovery = new RecoveryWindow(Services.GetRequiredService<RecoveryViewModel>()); recovery.Closed += (_, _) => recovery = null; }
        await recovery.ReloadAsync();
        recovery.Activate();
    }

    void Quit()
    {
        quitRequested = true;
        hold?.Dispose(); toggleKey?.Dispose(); paletteKey?.Dispose(); tray?.Dispose();
        try { surface?.DisposeAsync().AsTask().Wait(1500); } catch (Exception) { }
        Exit();
    }
}
