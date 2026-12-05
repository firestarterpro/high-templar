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
    FlaUiaProbe? probe;
    CommandCenterViewModel? shellVm;
    bool quitRequested, quitting;

    static readonly Lazy<RollingTraceLog?> SurfaceTraceLog = new(() => OpenLog("surface-trace.log"));
    static readonly Lazy<RollingTraceLog?> UiErrorLog = new(() => OpenLog("ui-errors.log"));

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    /// <summary>
    /// An exception thrown inside a UI callback (a dispatcher item, an event handler) must become a log line and a notice, not the end of the
    /// process: the tray, HUD and hotkeys are what the user relies on. Only the exception type and HRESULT are logged, never its message.
    /// </summary>
    void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        try { UiErrorLog.Value?.Write($"{DateTimeOffset.Now:O} {e.Exception?.GetType().Name ?? "Unknown"} 0x{e.Exception?.HResult ?? 0:X8}"); } catch (Exception) { }
        try { shellVm?.ShowNotice("Something went wrong in the window. Dictation keeps running; details are in the logs folder (ui-errors.log)."); } catch (Exception) { }
    }

    static RollingTraceLog? OpenLog(string fileName)
    {
        try { return new RollingTraceLog(Path.Combine(HighTemplarPaths.ForCurrentUser().Logs, fileName)); }
        catch (Exception) { return null; }
    }

    /// <summary>Adapts DictationService hold start and stop (Result values are reported through the HUD state, not thrown).</summary>
    sealed class HoldAdapter(DictationService service) : IHoldDictation
    {
        public async Task HoldStartAsync() => await service.HoldStartAsync();
        /// <summary>Carries the refusal reason (no microphone, permission) to the hold controller, which reports it.</summary>
        public async Task<Result<Guid>> TryHoldStartAsync() => await service.HoldStartAsync();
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
        probe = new FlaUiaProbe();
        services.AddHighTemplarWindows(probe);
        services.AddHighTemplarShell(k => KeyNames.TryParse(k, out _));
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
        shellVm = vm;
        var settings = Services.GetRequiredService<ISettingsSource>();
        var trayVm = Services.GetRequiredService<TrayViewModel>();
        main = new MainWindow(vm);
        hud = new HudWindow(vm.Hud);
        cues = new CuePlayer(Path.Combine(AppContext.BaseDirectory, "Assets"));
        // Engine events arrive on pool threads; the view model posts them to this UI queue before touching anything.
        vm.Attach(work => main.DispatcherQueue.TryEnqueue(() => work()));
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

        // Start and stop cues, driven by state changes so hotkey, hold and silence-stop all play them. The cue is decided from the change
        // itself (from and to), not from a remembered last state, and played on the UI queue, so near-simultaneous changes cannot race.
        Services.GetRequiredService<DictationService>().StateChanged += change =>
        {
            var cue = CueRules.For(change.From, change.To);
            if (cue == Cue.None) return;
            main.DispatcherQueue.TryEnqueue(() =>
            {
                if (!Services.GetRequiredService<ProtectedSettingsStore>().Persisted.Sounds) return;
                if (cue == Cue.Start) cues?.PlayStart(); else cues?.PlayStop();
            });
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
            () => trayVm.BuildMenu().Select((m, i) => new TrayEntry(i + 1, m.Title, m.Enabled, m.Command)).ToList());
        tray.Opened += () => main.DispatcherQueue.TryEnqueue(ShowMain);
        // The command comes from the entry that was displayed, not from a fresh menu, so a menu that changed while it was open cannot run a different item.
        tray.EntryChosen += entry => main.DispatcherQueue.TryEnqueue(async () =>
        {
            switch (entry.Command)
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

        if (Services.GetService<IAudioSource>() is WaveInAudioSource wave) wave.DeviceFallback += text => vm.ShowNotice(text);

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
                _ => main!.DispatcherQueue.TryEnqueue(ShowMain), () => ShowLogsFolder(), Services.GetRequiredService<TranscriptUseCases>());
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
            try { StartupErrorLog.TryWrite(HighTemplarPaths.ForCurrentUser().Logs, "surface-start-error.txt", $"{DateTimeOffset.Now:O} {e.GetType().Name}: {e.Message}"); } catch (Exception) { }
        }
    }

    /// <summary>Surface trace: message kind, name, size and timing only, never bodies (contract section 3). Kept next to the diagnostics log.</summary>
    static void SurfaceTrace(string line)
    {
        // One locked, size-capped log that creates its folder: the trace callback is called from several pipe tasks at once.
        try { SurfaceTraceLog.Value?.Write($"{DateTimeOffset.Now:HH:mm:ss.fff} {line}"); } catch (Exception) { }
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
        hold.StartFailed += reason => vm.ReportStartFailure(reason); // a refused start (no microphone, permission) is told, not swallowed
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

    /// <summary>
    /// Ordered shutdown: stop taking input, finish (or after a budget, cancel) the dictation in flight so its take is saved, then dispose the
    /// surface server, the UIA probe and the service provider. Exit always runs last.
    /// </summary>
    async void Quit()
    {
        if (quitting) return;
        quitting = true; quitRequested = true;
        try
        {
            hold?.Dispose(); toggleKey?.Dispose(); paletteKey?.Dispose(); tray?.Dispose(); // no new input while the last take finishes
            var session = Services is null ? null : new DictationShutdownSession(Services.GetRequiredService<DictationService>());
            await AppShutdown.RunAsync(session, ShutdownBudget.Default, [cues, surface, probe, Services]);
        }
        catch (Exception) { }
        finally { Exit(); }
    }
}
