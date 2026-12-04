using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Timer = System.Windows.Forms.Timer;

namespace HighTemplar;

/// <summary>Frameless WebView2 shell. All visible UI is HTML; this class owns the engine and bridge.</summary>
sealed class MainWindow : Form
{
    readonly StateStore store;
    readonly State state;
    readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false });
    Groq Provider => new(http, state.UseOpenAI);
    readonly WebView2 web = new() { Dock = DockStyle.Fill };
    readonly NotifyIcon tray;
    readonly Timer limit = new() { Interval = Microphone.Seconds * 1000 };
    readonly Timer expiry = new() { Interval = 60_000 };
    readonly Timer meterClock = new() { Interval = 100 };
    readonly Timer releaseKeys = new() { Interval = 100 };
    readonly Timer targetWatch = new() { Interval = 900 };
    Microphone? microphone;
    Target? target;
    Target? lastTarget;
    Entry? latest;
    string? result;
    string statusText = "";
    DateTimeOffset captured;
    // A paste result stays on the status line this long before an idle message replaces it.
    const int OutcomeHoldMs = 8000;
    readonly Timer holdClock = new() { Interval = 250 };
    long holdUntil;
    string? heldIdle;
    // Paste result per log entry, for this run only.
    readonly Dictionary<Guid, string> outcomes = new();
    // Window the current session last pasted into, so later segments get a leading space.
    nint sessionPasted;
    bool busy, exiting, hotkey, loaded;
    StopKeys? stopKeys;
    bool manualSession;
    Rectangle normalBounds;
    int view;
    bool session, stopRequested, pumping, segmentHeard;
    readonly Queue<Segment> segments = new();
    long dragX, dragY;
    RECT dragRect;

    static readonly string[] ViewNames = ["NORMAL", "COMPACT", "MINI", "TRANSCRIPT"];

    // The console shows six plates. Raw and Clean are merged as "Default" (Clean),
    // Plain English stays available to Auto Mode but is no longer a menu plate.
    static readonly Mode[] ModeMenu =
        [Mode.Coding, Mode.PromptBuilder, Mode.Clean, Mode.Shorthand, Mode.Formal, Mode.LlmLowUsage];

    sealed record Segment(byte[] Audio, DateTimeOffset Captured, Target? Target, string App);

    public MainWindow(StateStore store, State state)
    {
        this.store = store;
        this.state = state;

        Text = "Psionic Storm";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(10, 7, 5);
        Icon = LoadIcon();
        TopMost = state.Pinned;
        MinimumSize = new Size(800, 640);
        var area = Screen.PrimaryScreen!.WorkingArea;
        int width = Math.Min(1120, Math.Max(MinimumSize.Width, area.Width - 48));
        int height = Math.Min(920, Math.Max(MinimumSize.Height, area.Height - 48));
        Size = new Size(width, height);
        Location = new Point(area.Right - width - 24, area.Top + 24);
        SetStyle(ControlStyles.ResizeRedraw, true);

        web.DefaultBackgroundColor = Color.FromArgb(10, 7, 5);
        web.Dock = DockStyle.None;
        web.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
        Controls.Add(web);
        LayoutWeb();
        ClientSizeChanged += (_, _) => LayoutWeb();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Show toolbar", null, (_, _) => Reveal());
        menu.Items.Add("Copy transcript", null, (_, _) => Copy(result));
        menu.Items.Add("Exit", null, (_, _) => { exiting = true; Close(); });
        tray = new NotifyIcon { Text = "High Templar: Psionic Storm", Icon = Icon, Visible = true, ContextMenuStrip = menu };
        tray.DoubleClick += (_, _) => Reveal();

        Shown += async (_, _) =>
        {
            PlaceOnScreen();
            ApplyViewArgument();
            ApplyView(state.View, false);
            await StartWebView();
        };
        FormClosing += OnClosing;
        Deactivate += (_, _) => BeginInvoke(() => { if (microphone == null && !busy) lastTarget = Target.Capture() ?? lastTarget; });
        ResizeEnd += (_, _) =>
        {
            if (view != 0) return;
            normalBounds = Bounds;
            state.WindowX = Left;
            state.WindowY = Top;
            Save();
        };

        limit.Tick += async (_, _) =>
        {
            if (session) await FinalizeSegmentAsync();
            else await FinishAsync();
        };
        expiry.Tick += (_, _) => Expire();
        releaseKeys.Tick += (_, _) =>
        {
            if (stopKeys?.CanRetire != true) return;
            stopKeys.Dispose();
            stopKeys = null;
            releaseKeys.Stop();
        };
        holdClock.Tick += (_, _) =>
        {
            if (heldIdle is { } idle && Environment.TickCount64 >= holdUntil) Status(idle);
        };
        meterClock.Tick += (_, _) =>
        {
            if (microphone is not { } mic) return;
            mic.Poll();
            Send("onLevelChange", new { level = mic.LevelPercent });
            if (mic.Heard) segmentHeard = true;

            if (!session)
            {
                if (!manualSession && !mic.Heard && mic.QuietMs >= 10000) CancelRecording("No speech detected");
                else if (!manualSession && mic.Heard && mic.QuietMs >= Math.Max(800, state.PauseMs)) _ = FinishAsync();
                return;
            }

            int idle = Math.Clamp(state.IdleStopMs, 15000, 120000);
            if (segmentHeard)
            {
                int hangover = Hangover(mic);
                bool hard = (DateTimeOffset.UtcNow - captured).TotalMilliseconds >= Math.Clamp(state.HardEndMs, 10000, 55000);
                if (mic.QuietMs >= hangover || hard) _ = FinalizeSegmentAsync();
            }
            else if (mic.QuietMs >= idle)
            {
                _ = StopSessionAsync("Stopped · no speech");
            }
        };
        targetWatch.Tick += (_, _) =>
        {
            if (microphone != null || busy) return;
            lastTarget = Target.Capture() ?? lastTarget;
        };
        targetWatch.Start();
        Expire();
        expiry.Start();
    }

    static Icon LoadIcon()
    {
        using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("HighTemplar.Assets.templar.ico")
            ?? throw new InvalidOperationException("Missing application icon.");
        using var icon = new Icon(stream);
        return (Icon)icon.Clone();
    }

    // A thin native frame around the WebView2 lets the form handle resize hit-tests itself.
    const int EdgeGrip = 6;

    void LayoutWeb()
    {
        int inset = Math.Max(3, LogicalToDeviceUnits(EdgeGrip));
        web.Bounds = new Rectangle(
            inset,
            inset,
            Math.Max(1, ClientSize.Width - inset * 2),
            Math.Max(1, ClientSize.Height - inset * 2));
    }

    void PlaceOnScreen()
    {
        var area = Screen.FromControl(this).WorkingArea;
        if (state.WindowX is int x && state.WindowY is int y && Screen.AllScreens.Any(s => s.WorkingArea.Contains(x, y)))
            Location = new Point(x, y);
        Left = Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width));
        Top = Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height));
    }

    async Task StartWebView()
    {
        try
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "High Templar", "WebView2");
            Directory.CreateDirectory(folder);
            var environment = await CoreWebView2Environment.CreateAsync(null, folder);
            await web.EnsureCoreWebView2Async(environment);
            var core = web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.WebMessageReceived += OnWebMessage;
            core.NavigationCompleted += (_, _) =>
            {
                loaded = true;
                PushState();
                PushHistory();
                SendTranscript();
                SendStatus();
            };
            string ui = Path.Combine(AppContext.BaseDirectory, "ui");
            core.SetVirtualHostNameToFolderMapping("psionic.local", ui, CoreWebView2HostResourceAccessKind.Allow);
            core.Navigate("https://psionic.local/index.html");
        }
        catch (WebView2RuntimeNotFoundException)
        {
            InstallPrompt();
            exiting = true;
            Close();
        }
        catch (Exception error)
        {
            MessageBox.Show($"High Templar: Psionic Storm could not start its interface.\n\n{StartupFailure.Code(error)}", "High Templar");
            exiting = true;
            Close();
        }
    }

    static void InstallPrompt()
    {
        var answer = MessageBox.Show(
            "High Templar: Psionic Storm needs the Microsoft Edge WebView2 Runtime.\n\nInstall it now from Microsoft?",
            "Psionic Storm — missing WebView2 Runtime",
            MessageBoxButtons.YesNo, MessageBoxIcon.Information);
        if (answer == DialogResult.Yes)
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://go.microsoft.com/fwlink/p/?LinkId=2124703") { UseShellExecute = true });
    }

    // ── Bridge ────────────────────────────────────────────────────────────
    async void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string action = "";
        JsonElement args = default;
        try
        {
            using var document = JsonDocument.Parse(e.WebMessageAsJson);
            action = document.RootElement.TryGetProperty("action", out var a) ? a.GetString() ?? "" : "";
            if (document.RootElement.TryGetProperty("args", out var value) && value.ValueKind == JsonValueKind.Object)
                args = value.Clone();
            await HandleAction(action, args);
        }
        catch (Exception error)
        {
            Status(Error(error));
        }
    }

    Task HandleAction(string action, JsonElement a)
    {
        switch (action)
        {
            case "ready": PushState(); PushHistory(); SendTranscript(); SendStatus(); break;
            case "startDictation": return StartAsync();
            case "stopDictation": return StopAsync();
            case "setMode":
                if (Enum.TryParse<Mode>(Str(a, "mode"), true, out var mode)) return SetModeAsync(mode);
                break;
            case "copyTranscript":
                string text = Str(a, "text");
                Copy(text.Length > 0 ? text : result);
                break;
            case "clearHistory": ClearHistory(); break;
            case "selectHistory": SelectHistory(Str(a, "id")); break;
            case "setAuto": state.Auto = Bool(a, "value", state.Auto); Save(); PushState(); break;
            case "setLearning":
                if (Enum.TryParse<Level>(Str(a, "value"), true, out var level)) { state.Learning = level; Save(); PushState(); }
                break;
            case "setSound": state.Sounds = Bool(a, "value", state.Sounds); Save(); PushState(); break;
            case "setEmoji": state.EmojiEnabled = Bool(a, "value", state.EmojiEnabled); Save(); PushState(); break;
            case "setPinned": state.Pinned = TopMost = Bool(a, "value", state.Pinned); Save(); PushState(); break;
            case "setContinuous": state.Continuous = Bool(a, "value", state.Continuous); Save(); PushState(); break;
            case "setCompact":
            case "cycleView": CycleView(); break;
            case "setView": ApplyView(Int(a, "value", state.View)); break;
            case "setTiming":
                switch (Str(a, "key"))
                {
                    case "pauseMs": state.PauseMs = Math.Clamp(Int(a, "value", state.PauseMs), 800, 3000); break;
                    case "hardEndMs": state.HardEndMs = Math.Clamp(Int(a, "value", state.HardEndMs), 10000, 55000); break;
                    case "idleStopMs": state.IdleStopMs = Math.Clamp(Int(a, "value", state.IdleStopMs), 15000, 120000); break;
                    case "guardMs": state.GuardMs = Math.Clamp(Int(a, "value", state.GuardMs), 0, 3000); break;
                }
                if (Bool(a, "save", false)) Save();
                PushState();
                break;
            case "setSensitivity":
                state.Sensitivity = Math.Clamp(Int(a, "value", state.Sensitivity), 0, 100);
                if (microphone != null) microphone.Activity.Sensitivity = state.Sensitivity;
                if (Bool(a, "save", false)) Save();
                PushState();
                break;
            case "saveSettings": SaveSettings(a); break;
            case "clearSyntax": state.Preferences.Clear(); Save(); PushState(); Status("Learned syntax cleared"); break;
            case "openExternal": OpenExternal(Str(a, "url")); break;
            case "minimize": WindowState = FormWindowState.Minimized; break;
            case "toggleMaximize": WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; break;
            case "close": exiting = true; Close(); break;
            case "dragStart": DragStart(); break;
            case "dragMove": DragMove(); break;
            case "dragEnd": break;
        }
        return Task.CompletedTask;
    }

    void Send(string type, object? payload)
    {
        if (!loaded || web.CoreWebView2 == null) return;
        try { web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { type, payload })); }
        catch (InvalidOperationException) { }
        catch (COMException) { }
    }

    void PushState()
    {
        string[] devices;
        try { devices = Microphone.Devices().Values.Distinct().Take(24).ToArray(); }
        catch (Exception) { devices = []; }
        Send("onStateUpdate", new
        {
            mode = state.Last.ToString(),
            modes = ModeMenu.Select(mode => mode.ToString()).ToArray(),
            auto = state.Auto,
            learning = state.Learning.ToString(),
            sounds = state.Sounds,
            emoji = state.EmojiEnabled,
            pinned = state.Pinned,
            continuous = state.Continuous,
            view = Math.Clamp(state.View, 0, 3),
            viewName = ViewNames[Math.Clamp(state.View, 0, 3)],
            sensitivity = state.Sensitivity,
            pauseMs = state.PauseMs,
            hardEndMs = state.HardEndMs,
            idleStopMs = state.IdleStopMs,
            guardMs = state.GuardMs,
            shortcut = state.Shortcut.ToString(),
            provider = state.UseOffline ? "offline" : state.UseOpenAI ? "openai" : "groq",
            hasKey = state.ActiveKey.Length > 0,
            offlineInstalled = OfflineWhisper.Installed,
            device = state.InputDevice,
            devices,
            recording = microphone != null,
            session,
            busy,
            transcript = result ?? "",
            status = statusText,
            latestId = latest?.Id.ToString() ?? "",
            preferences = state.Preferences.Count
        });
    }

    void PushHistory() => Send("onHistoryUpdate", state.History.AsEnumerable().Reverse().Take(100).Select(entry => new
    {
        id = entry.Id.ToString(),
        time = entry.Captured.LocalDateTime.ToString("h:mm tt"),
        stamp = entry.Captured.LocalDateTime.ToString("M/d/yyyy h:mm tt"),
        app = entry.App,
        raw = entry.Raw,
        text = entry.Versions.Count > 0 ? entry.Versions[^1].Text : entry.Raw,
        mode = entry.Versions.Count > 0 ? entry.Versions[^1].Mode.ToString() : Mode.Raw.ToString(),
        outcome = outcomes.GetValueOrDefault(entry.Id, "")
    }));

    void SendTranscript() => Send("onTranscriptUpdate", new { text = result ?? "", mode = state.Last.ToString() });

    void SendStatus() => Send("onStatusChange", new
    {
        text = statusText.Length > 0 ? statusText : Ready(),
        recording = microphone != null,
        busy,
        mode = state.Last.ToString()
    });

    // ── Dictation ─────────────────────────────────────────────────────────
    Task StartAsync()
    {
        if (exiting) return Task.CompletedTask;
        if (microphone != null || session) return StopAsync();
        if (busy) return Task.CompletedTask;
        if (state.UseOffline ? !OfflineWhisper.Installed : state.ActiveKey.Length == 0)
        {
            Status("Add your API key in Settings.");
            Send("openSettings", null);
            Reveal();
            return Task.CompletedTask;
        }
        return state.Continuous ? BeginSessionAsync() : StartOneShotAsync();
    }

    Task StopAsync()
    {
        if (session) return StopSessionAsync();
        return FinishAsync();
    }

    Task BeginSessionAsync()
    {
        try
        {
            session = true;
            stopRequested = false;
            sessionPasted = 0;
            OpenCapture();
            if (state.Sounds) Cues.Start.Play();
            Status("Listening · F9 to stop");
            PushState();
        }
        catch (Exception error)
        {
            session = false;
            CleanupRecording();
            Status(Error(error));
        }
        return Task.CompletedTask;
    }

    void OpenCapture()
    {
        target = Target.Capture() ?? lastTarget;
        captured = DateTimeOffset.UtcNow;
        segmentHeard = false;
        microphone = new Microphone(state.InputDevice);
        microphone.Activity.Sensitivity = state.Sensitivity;
        meterClock.Start();
        limit.Start();
    }

    int Hangover(Microphone mic) =>
        Math.Clamp(Math.Max(state.PauseMs, 1200) + Math.Min(800, mic.Activity.NoiseFloor * 2), 1200, 3000);

    Task StartOneShotAsync()
    {
        if (busy || exiting || microphone != null) return Task.CompletedTask;
        try
        {
            target = Target.Capture() ?? lastTarget;
            captured = DateTimeOffset.UtcNow;
            manualSession = !state.SilenceStop;
            if (manualSession && target != null)
            {
                stopKeys ??= new StopKeys(() =>
                {
                    try { BeginInvoke(() => _ = FinishAsync()); }
                    catch (InvalidOperationException) when (Disposing || IsDisposed || !IsHandleCreated) { }
                });
            }
            microphone = new Microphone(state.InputDevice);
            microphone.Activity.Sensitivity = state.Sensitivity;
            if (manualSession && target != null) { stopKeys!.Arm(target.Window); releaseKeys.Start(); }
            meterClock.Start();
            if (state.Sounds) Cues.Start.Play();
            limit.Start();
            Status(manualSession
                ? target != null ? "Listening · Space or Enter to finish" : "Listening · F9 to finish"
                : $"Listening · finish after {state.PauseMs / 1000.0:g} s of silence");
            PushState();
        }
        catch (Exception error)
        {
            CleanupRecording();
            Status(Error(error));
        }
        return Task.CompletedTask;
    }

    async Task FinalizeSegmentAsync()
    {
        await Task.CompletedTask;
        if (microphone is not { } mic) return;
        microphone = null;
        limit.Stop();
        meterClock.Stop();
        Send("onLevelChange", new { level = 0 });
        byte[]? audio = null;
        try { audio = mic.Stop(); }
        catch (InvalidOperationException) { }
        finally { mic.Dispose(); }

        // Snapshot the take before OpenCapture resets the target and timestamp.
        DateTimeOffset segmentCaptured = captured;
        Target? segmentTarget = target;
        bool keep = session && !stopRequested;
        if (keep)
        {
            try { OpenCapture(); }
            catch (Exception error) { session = false; Status(Error(error)); }
        }
        // Silence-only takes are never sent: Whisper invents "Thank you." on silence.
        if (audio is { Length: > 44 } && mic.Heard)
        {
            segments.Enqueue(new Segment(audio, segmentCaptured, segmentTarget, segmentTarget?.App ?? ""));
            _ = PumpAsync();
        }
        if (keep) Idle(pumping || segments.Count > 0 ? "Listening · processing previous" : "Listening · F9 to stop");
        else if (segments.Count == 0 && !pumping) Idle(Ready());
        PushState();
    }

    async Task StopSessionAsync(string? message = null)
    {
        await Task.CompletedTask;
        bool was = session || microphone != null;
        session = false;
        stopRequested = true;
        if (microphone is { } mic)
        {
            microphone = null;
            limit.Stop();
            meterClock.Stop();
            Send("onLevelChange", new { level = 0 });
            byte[]? audio = null;
            try { audio = mic.Stop(); }
            catch (InvalidOperationException) { }
            finally { mic.Dispose(); }
            if (audio is { Length: > 44 } && mic.Heard)
                segments.Enqueue(new Segment(audio, captured, target, target?.App ?? ""));
        }
        if (was && state.Sounds) Cues.Stop.Play();
        if (segments.Count > 0 || pumping)
        {
            Status("Finishing…");
            _ = PumpAsync();
        }
        else
        {
            if (message != null) Status(message);
            else Idle(Ready());
        }
        PushState();
    }

    async Task PumpAsync()
    {
        if (pumping) return;
        pumping = true;
        try
        {
            while (segments.Count > 0)
            {
                var segment = segments.Dequeue();
                busy = true;
                PushState();
                Status("Transcribing…");
                try { await ProcessSegmentAsync(segment); }
                catch (Exception error) { if (!exiting) Status(Error(error)); }
                busy = false;
                PushState();
            }
        }
        finally
        {
            pumping = false;
            busy = false;
            if (microphone != null && session) Idle("Listening · F9 to stop");
            else if (segments.Count == 0) Idle(Ready());
            PushState();
            SendStatus();
        }
    }

    async Task ProcessSegmentAsync(Segment segment)
    {
        byte[] audio = segment.Audio;
        string app = segment.App;
        string key = state.ActiveKey;
        var provider = Provider;
        var words = state.Relevant(app, Kind.Vocabulary).Concat(state.Relevant(app, Kind.Replacement)).Select(p => p.Value);
        string raw;
        try
        {
            raw = state.UseOffline ? await OfflineWhisper.Transcribe(audio) : await provider.Transcribe(audio, key, words);
        }
        finally { Array.Clear(audio); }
        if (exiting) return;

        var stopPattern = @"\bstop (listening|dictation)\b[.!?]*";
        bool stopCommand = System.Text.RegularExpressions.Regex.IsMatch(raw, stopPattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (stopCommand)
        {
            raw = System.Text.RegularExpressions.Regex.Replace(raw, stopPattern, "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
            if (microphone != null)
            {
                microphone.Dispose();
                microphone = null;
                limit.Stop();
                meterClock.Stop();
                Send("onLevelChange", new { level = 0 });
            }
            session = false;
            stopRequested = true;
            if (state.Sounds) Cues.Stop.Play();
        }
        if (raw.Length == 0)
        {
            if (stopCommand) Status("Stopped listening");
            return;
        }

        var entry = new Entry(Guid.NewGuid(), segment.Captured, app, raw, []);
        state.History.Add(entry);
        latest = entry;
        result = raw;
        var mode = state.UseOffline ? Mode.Raw : state.Select(raw, app);
        state.Last = mode;
        if (!state.Auto && app.Length > 0) state.Observe(Kind.AppMode, "", mode.ToString(), app);
        state.ObserveSpeech(raw, app);
        Save();
        PushHistory();
        SendTranscript();
        PushState();
        if (mode != Mode.Raw)
        {
            Status($"Applying {ModeName(mode)}…");
            result = await Convert(entry, mode, key, provider, allowHidden: true);
            SendTranscript();
            PushHistory();
        }
        Save();
        // Segments are trimmed, so later ones in the same window need a space to stay apart.
        nint window = segment.Target?.Window ?? 0;
        bool pasted = await Desktop.Paste(segment.Target, window != 0 && window == sessionPasted ? " " + result : result, Handle);
        if (pasted) sessionPasted = window;
        Outcome(entry, mode, pasted, stopCommand ? " · Stopped listening" : "");
    }

    // Shows the paste result, holds it on the status line and records it in the log.
    void Outcome(Entry entry, Mode mode, bool pasted, string suffix = "")
    {
        string text = pasted
            ? "Pasted" + (Desktop.Note.Length > 0 ? " · " + Desktop.Note : "")
            : "Not pasted: " + Desktop.Reason + " · Copy available";
        outcomes[entry.Id] = text;
        PushHistory();
        Status(ModeName(mode) + " · " + text + suffix);
        holdUntil = Environment.TickCount64 + OutcomeHoldMs;
        if (!pasted && !Visible) tray.ShowBalloonTip(1600, "High Templar: Psionic Storm", statusText, ToolTipIcon.Info);
    }

    // Idle messages wait until a held paste result has been readable long enough.
    void Idle(string message)
    {
        if (Environment.TickCount64 >= holdUntil) { Status(message); return; }
        heldIdle = message;
        holdClock.Start();
    }

    void CancelRecording(string message)
    {
        if (microphone == null) return;
        CleanupRecording();
        Status(message);
        PushState();
    }

    void CleanupRecording()
    {
        if (state.Sounds && microphone != null) Cues.Stop.Play();
        microphone?.Dispose();
        microphone = null;
        limit.Stop();
        meterClock.Stop();
        Send("onLevelChange", new { level = 0 });
        if (manualSession) stopKeys?.Complete(state.GuardMs);
    }

    async Task FinishAsync()
    {
        if (microphone is not { } recording) return;
        microphone = null;
        limit.Stop();
        meterClock.Stop();
        Send("onLevelChange", new { level = 0 });
        if (manualSession) stopKeys?.Processing();
        if (state.Sounds) Cues.Stop.Play();
        busy = true;
        long inserted = 0;
        byte[]? audio = null;
        try
        {
            using (recording) audio = recording.Stop();
            if (!recording.Heard)
            {
                Status("No speech detected");
                return;
            }
            Status("Transcribing…");
            string app = target?.App ?? "";
            string key = state.ActiveKey;
            var provider = Provider;
            var words = state.Relevant(app, Kind.Vocabulary).Concat(state.Relevant(app, Kind.Replacement)).Select(p => p.Value);
            string raw = state.UseOffline ? await OfflineWhisper.Transcribe(audio) : await provider.Transcribe(audio, key, words);
            Array.Clear(audio);
            audio = null;
            if (exiting) return;
            var entry = new Entry(Guid.NewGuid(), captured, app, raw, []);
            state.History.Add(entry);
            latest = entry;
            result = raw;
            var mode = state.UseOffline ? Mode.Raw : state.Select(raw, app);
            state.Last = mode;
            if (!state.Auto && app.Length > 0) state.Observe(Kind.AppMode, "", mode.ToString(), app);
            state.ObserveSpeech(raw, app);
            Save();
            PushHistory();
            SendTranscript();
            PushState();
            if (mode != Mode.Raw)
            {
                Status($"Applying {ModeName(mode)}…");
                result = await Convert(entry, mode, key, provider, allowHidden: true);
                SendTranscript();
                PushHistory();
            }
            Save();
            bool pasted = await Desktop.Paste(target, result, Handle);
            if (pasted) inserted = Desktop.LastInsertion;
            Outcome(entry, mode, pasted);
        }
        catch (Exception error) { if (!exiting) Status(Error(error)); }
        finally
        {
            int guard = inserted == 0 ? state.GuardMs : (int)Math.Max(0, inserted + state.GuardMs - Environment.TickCount64);
            if (manualSession) stopKeys?.Complete(guard);
            if (audio != null) Array.Clear(audio);
            busy = false;
            PushState();
            SendStatus();
        }
    }

    async Task SetModeAsync(Mode mode)
    {
        state.Last = mode;
        state.Auto = false;
        Save();
        PushState();
        SendTranscript();
        await RewriteAsync(mode);
    }

    async Task RewriteAsync(Mode mode)
    {
        if (latest is not { } entry)
        {
            Status($"Mode · {ModeName(mode)}");
            return;
        }
        if (mode == Mode.Raw)
        {
            result = entry.Raw;
            SendTranscript();
            Status("Raw transcript");
            PushState();
            return;
        }
        var cached = entry.Versions.LastOrDefault(v => v.Mode == mode);
        if (cached != null)
        {
            result = cached.Text;
            SendTranscript();
            Status(ModeName(mode));
            PushState();
            return;
        }
        if (state.UseOffline)
        {
            Status("Offline mode transcribes raw text only.");
            return;
        }
        if (busy || microphone != null) return;
        busy = true;
        try
        {
            Status($"Applying {ModeName(mode)}…");
            result = await Convert(entry, mode, state.ActiveKey, Provider, allowHidden: true);
            SendTranscript();
            PushHistory();
            PushState();
            Status(ModeName(mode));
        }
        catch (Exception error) { Status(Error(error)); }
        finally { busy = false; SendStatus(); }
    }

    async Task<string> Convert(Entry entry, Mode mode, string key, Groq provider, bool allowHidden = false)
    {
        if (state.UseOffline && mode != Mode.Raw) throw new InvalidOperationException("Choose a cloud provider to convert this transcript.");
        if (mode != Mode.Raw && key.Length == 0) throw new InvalidOperationException("Add your API key in Settings.");
        if (!allowHidden && !state.History.Contains(entry)) throw new InvalidOperationException("This entry has expired or was cleared.");
        var hints = state.Relevant(entry.App, Kind.Replacement)
            .Where(p => entry.Raw.Contains(p.Input, StringComparison.OrdinalIgnoreCase))
            .Concat(state.Relevant(entry.App, Kind.Formatting));
        string text = await provider.Transform(entry.Raw, mode, key, hints);
        if (!exiting && mode != Mode.Raw && state.History.Contains(entry))
        {
            entry.Versions.Add(new(mode, text));
            Save();
        }
        return text;
    }

    void SelectHistory(string id)
    {
        if (!Guid.TryParse(id, out var guid)) return;
        var entry = state.History.FirstOrDefault(e => e.Id == guid);
        if (entry == null) return;
        latest = entry;
        result = entry.Versions.Count > 0 ? entry.Versions[^1].Text : entry.Raw;
        if (entry.Versions.Count > 0) state.Last = entry.Versions[^1].Mode;
        Save();
        SendTranscript();
        PushState();
        Status("Loaded flight log entry");
    }

    void ClearHistory()
    {
        state.History.Clear();
        latest = null;
        result = null;
        Save();
        PushHistory();
        SendTranscript();
        PushState();
        Status("Flight log cleared");
    }

    void Copy(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try { Clipboard.SetText(text); Status("Copied"); }
        catch (ExternalException) { Status("Clipboard is in use. Try Copy again."); }
    }

    // ── Settings & window ─────────────────────────────────────────────────
    void SaveSettings(JsonElement a)
    {
        if (microphone != null || busy) { Status("Finish dictation before changing settings."); return; }
        if (Enum.TryParse<Keys>(Str(a, "shortcut", state.Shortcut.ToString()), true, out var requested) && requested != state.Shortcut)
        {
            if (hotkey) UnregisterHotKey(Handle, 1);
            if (!RegisterHotKey(Handle, 1, 0x4000, (uint)requested))
            {
                hotkey = RegisterHotKey(Handle, 1, 0x4000, (uint)state.Shortcut);
                Status($"{requested} is already assigned. Choose another function key.");
                return;
            }
            hotkey = true;
            state.Shortcut = requested;
        }
        string provider = Str(a, "provider", state.UseOffline ? "offline" : state.UseOpenAI ? "openai" : "groq");
        state.UseOffline = provider == "offline";
        state.UseOpenAI = provider == "openai";
        bool remove = Bool(a, "removeKey", false);
        string key = Str(a, "apiKey").Trim();
        if (!state.UseOffline && (remove || key.Length > 0))
        {
            string value = remove ? "" : key;
            if (state.UseOpenAI) state.OpenAIKey = value; else state.Key = value;
        }
        state.Continuous = Bool(a, "continuous", state.Continuous);
        state.PauseMs = Math.Clamp(Int(a, "pauseMs", state.PauseMs), 800, 3000);
        state.HardEndMs = Math.Clamp(Int(a, "hardEndMs", state.HardEndMs), 10000, 55000);
        state.IdleStopMs = Math.Clamp(Int(a, "idleStopMs", state.IdleStopMs), 15000, 120000);
        state.GuardMs = Math.Clamp(Int(a, "guardMs", state.GuardMs), 0, 3000);
        state.Sensitivity = Math.Clamp(Int(a, "sensitivity", state.Sensitivity), 0, 100);
        state.InputDevice = Str(a, "device", state.InputDevice);
        if (Enum.TryParse<Level>(Str(a, "learning", state.Learning.ToString()), true, out var learning)) state.Learning = learning;
        if (Save())
        {
            Status(Ready());
            PushState();
        }
    }

    void CycleView() => ApplyView((view + 1) % ViewNames.Length);

    void ApplyView(int target, bool announce = true)
    {
        target = Math.Clamp(target, 0, ViewNames.Length - 1);
        if (target == view && announce) return;
        var area = Screen.FromControl(this).WorkingArea;
        if (view == 0 && target != 0) normalBounds = Bounds;
        view = target;
        state.View = target;
        MinimumSize = target switch
        {
            1 => new Size(470, 268),
            2 => new Size(336, 104),
            3 => new Size(640, 420),
            _ => new Size(800, 640)
        };
        if (target == 0)
        {
            int width = Math.Min(1120, Math.Max(MinimumSize.Width, area.Width - 48));
            int height = Math.Min(920, Math.Max(MinimumSize.Height, area.Height - 48));
            var bounds = normalBounds.Width > 0
                ? normalBounds
                : new Rectangle(area.Right - width - 24, area.Top + 24, width, height);
            bounds.Width = Math.Clamp(bounds.Width, MinimumSize.Width, area.Width);
            bounds.Height = Math.Clamp(bounds.Height, MinimumSize.Height, area.Height);
            bounds.X = Math.Clamp(bounds.X, area.Left, Math.Max(area.Left, area.Right - bounds.Width));
            bounds.Y = Math.Clamp(bounds.Y, area.Top, Math.Max(area.Top, area.Bottom - bounds.Height));
            Bounds = bounds;
        }
        else
        {
            var size = target switch
            {
                1 => new Size(520, 300),
                2 => new Size(380, 118),
                _ => new Size(900, 640)
            };
            int width = Math.Min(size.Width, area.Width);
            int height = Math.Min(size.Height, area.Height);
            Bounds = new Rectangle(
                Math.Clamp(Left + (Width - width) / 2, area.Left, Math.Max(area.Left, area.Right - width)),
                Math.Clamp(Top + (Height - height) / 2, area.Top, Math.Max(area.Top, area.Bottom - height)),
                width, height);
        }
        LayoutWeb();
        Send("onViewUpdate", new { view, name = ViewNames[view] });
        if (announce) { Save(); PushState(); }
    }

    void ApplyViewArgument()
    {
        foreach (string argument in Environment.GetCommandLineArgs())
        {
            if (!argument.StartsWith("--view=", StringComparison.OrdinalIgnoreCase)) continue;
            string name = argument[7..];
            int index = Array.FindIndex(ViewNames, value => value.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) { state.View = index; return; }
        }
    }

    void DragStart()
    {
        GetCursorPos(out var point);
        GetWindowRect(Handle, out dragRect);
        dragX = point.X;
        dragY = point.Y;
    }

    void DragMove()
    {
        if (dragRect.Right == 0 || WindowState != FormWindowState.Normal) return;
        GetCursorPos(out var point);
        long x = dragRect.Left + point.X - dragX;
        long y = dragRect.Top + point.Y - dragY;
        SetWindowPos(Handle, 0, (int)x, (int)y, 0, 0, 0x0001 | 0x0004 | 0x0010);
        state.WindowX = (int)x;
        state.WindowY = (int)y;
    }

    static void OpenExternal(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
    }

    // ── Form lifecycle ────────────────────────────────────────────────────
    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ClassStyle |= 0x20000; // CS_DROPSHADOW for the frameless window
            return parameters;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        hotkey = RegisterHotKey(Handle, 1, 0x4000, (uint)state.Shortcut);
        Status(hotkey ? Ready() : $"{state.Shortcut} is in use. Change the shortcut in Settings.");
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (hotkey) UnregisterHotKey(Handle, 1);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0084 && WindowState == FormWindowState.Normal)
        {
            int grip = Math.Max(3, LogicalToDeviceUnits(EdgeGrip));
            long packed = message.LParam.ToInt64();
            int x = unchecked((short)(packed & 0xFFFF));
            int y = unchecked((short)((packed >> 16) & 0xFFFF));
            GetWindowRect(Handle, out var rect);
            bool left = x >= rect.Left && x < rect.Left + grip;
            bool right = x < rect.Right && x >= rect.Right - grip;
            bool top = y >= rect.Top && y < rect.Top + grip;
            bool bottom = y < rect.Bottom && y >= rect.Bottom - grip;
            if (left || right || top || bottom)
            {
                message.Result = (IntPtr)(top && left ? 13 : top && right ? 14 : bottom && left ? 16 : bottom && right ? 17 : left ? 10 : right ? 11 : top ? 12 : 15);
                return;
            }
        }
        if (message.Msg == 0x0312 && message.WParam == 1)
        {
            _ = ToggleAsync();
            return;
        }
        base.WndProc(ref message);
    }

    async Task ToggleAsync()
    {
        if (exiting) return;
        if (session || microphone != null) { await StopAsync(); return; }
        if (busy) return;
        await StartAsync();
    }

    void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (!exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
        exiting = true;
        releaseKeys.Dispose();
        meterClock.Dispose();
        targetWatch.Dispose();
        stopKeys?.Dispose();
        limit.Dispose();
        expiry.Dispose();
        microphone?.Dispose();
        tray.Dispose();
        http.Dispose();
    }

    void Expire()
    {
        if (state.Purge(DateTimeOffset.UtcNow))
        {
            if (latest != null && !state.History.Contains(latest)) { latest = null; result = null; SendTranscript(); }
            Save();
            PushHistory();
            PushState();
        }
    }

    bool Save()
    {
        try { store.Save(state); return true; }
        catch (Exception) { Status("Could not save protected local state."); return false; }
    }

    void Reveal()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        SetForegroundWindow(Handle);
    }

    void Status(string message)
    {
        holdUntil = 0;
        heldIdle = null;
        holdClock.Stop();
        statusText = message;
        SendStatus();
    }

    string Ready() => state.UseOffline
        ? OfflineWhisper.Installed ? $"Offline English · {state.Shortcut} to dictate" : "Extract the Offline folder from the ZIP"
        : state.ActiveKey.Length == 0 ? "Add your API key in Settings." : $"Ready · {state.Shortcut} to dictate";

    static string Error(Exception error) => error switch
    {
        OperationCanceledException => "Request timed out.",
        HttpRequestException => "Could not connect to the provider.",
        InvalidOperationException => error.Message,
        _ => "The operation failed."
    };

    internal static string ModeName(Mode mode) => mode switch
    {
        Mode.PlainEnglish => "Plain English",
        Mode.LlmLowUsage => "LLM Low Usage",
        Mode.PromptBuilder => "Prompt Builder",
        _ => mode.ToString()
    };

    static string Str(JsonElement args, string name, string fallback = "") =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? fallback : fallback;

    static int Int(JsonElement args, string name, int fallback) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) && value.TryGetInt32(out int number)
            ? number : fallback;

    static bool Bool(JsonElement args, string name, bool fallback) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) &&
        value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : fallback;

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint handle, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint handle, int id);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint handle, out RECT rect);
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint handle, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint handle);

    [StructLayout(LayoutKind.Sequential)]
    struct POINT { public int X, Y; }
}
