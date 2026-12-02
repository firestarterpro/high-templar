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
    uint clipboard;
    bool busy, exiting, hotkey, loaded;
    StopKeys? stopKeys;
    bool manualSession;
    Rectangle restoreBounds;
    bool compacted;
    long dragX, dragY;
    RECT dragRect;

    public MainWindow(StateStore store, State state)
    {
        this.store = store;
        this.state = state;

        Text = "Psionic Speech";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(10, 7, 5);
        Icon = LoadIcon();
        TopMost = state.Pinned;
        MinimumSize = new Size(720, 600);
        Size = new Size(1040, 900);
        Location = new Point(Screen.PrimaryScreen!.WorkingArea.Right - 1060, Screen.PrimaryScreen.WorkingArea.Top + 40);
        SetStyle(ControlStyles.ResizeRedraw, true);

        web.DefaultBackgroundColor = Color.FromArgb(10, 7, 5);
        Controls.Add(web);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Show toolbar", null, (_, _) => Reveal());
        menu.Items.Add("Copy transcript", null, (_, _) => Copy(result));
        menu.Items.Add("Exit", null, (_, _) => { exiting = true; Close(); });
        tray = new NotifyIcon { Text = "Psionic Speech", Icon = Icon, Visible = true, ContextMenuStrip = menu };
        tray.DoubleClick += (_, _) => Reveal();

        Shown += async (_, _) =>
        {
            PlaceOnScreen();
            if (state.Compact) ApplyCompact(true);
            await StartWebView();
        };
        FormClosing += OnClosing;
        Deactivate += (_, _) => BeginInvoke(() => { if (microphone == null && !busy) lastTarget = Target.Capture() ?? lastTarget; });
        ResizeEnd += (_, _) => { state.WindowX = Left; state.WindowY = Top; if (!compacted) Save(); };

        limit.Tick += async (_, _) => await FinishAsync();
        expiry.Tick += (_, _) => Expire();
        releaseKeys.Tick += (_, _) =>
        {
            if (stopKeys?.CanRetire != true) return;
            stopKeys.Dispose();
            stopKeys = null;
            releaseKeys.Stop();
        };
        meterClock.Tick += (_, _) =>
        {
            if (microphone is not { } mic) return;
            mic.Poll();
            Send("onLevelChange", new { level = mic.LevelPercent });
            if (!manualSession && !mic.Heard && mic.QuietMs >= 10000) CancelRecording("No speech detected");
            else if (!manualSession && mic.Heard && mic.QuietMs >= state.PauseMs) _ = FinishAsync();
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
            MessageBox.Show($"High Templar could not start its interface.\n\n{StartupFailure.Code(error)}", "High Templar");
            exiting = true;
            Close();
        }
    }

    static void InstallPrompt()
    {
        var answer = MessageBox.Show(
            "Psionic Speech needs the Microsoft Edge WebView2 Runtime.\n\nInstall it now from Microsoft?",
            "Psionic Speech — missing WebView2 Runtime",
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
            case "stopDictation": return FinishAsync();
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
            case "setCompact": state.Compact = Bool(a, "value", state.Compact); ApplyCompact(state.Compact); Save(); PushState(); break;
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
            case "resizeStart": ResizeStart(); break;
            case "resizeMove": ResizeMove(); break;
            case "resizeEnd": break;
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
            modes = Enum.GetNames<Mode>(),
            auto = state.Auto,
            learning = state.Learning.ToString(),
            sounds = state.Sounds,
            emoji = state.EmojiEnabled,
            pinned = state.Pinned,
            compact = state.Compact,
            sensitivity = state.Sensitivity,
            pauseMs = state.PauseMs,
            guardMs = state.GuardMs,
            shortcut = state.Shortcut.ToString(),
            provider = state.UseOffline ? "offline" : state.UseOpenAI ? "openai" : "groq",
            hasKey = state.ActiveKey.Length > 0,
            offlineInstalled = OfflineWhisper.Installed,
            device = state.InputDevice,
            devices,
            recording = microphone != null,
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
        mode = entry.Versions.Count > 0 ? entry.Versions[^1].Mode.ToString() : Mode.Raw.ToString()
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
        if (busy || exiting || microphone != null) return Task.CompletedTask;
        if (state.UseOffline ? !OfflineWhisper.Installed : state.ActiveKey.Length == 0)
        {
            Status("Add your API key in Settings.");
            Send("openSettings", null);
            Reveal();
            return Task.CompletedTask;
        }
        try
        {
            target = Target.Capture() ?? lastTarget;
            clipboard = Desktop.ClipboardSequence();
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
            bool pasted = await Desktop.Paste(target, result, clipboard, Handle);
            if (pasted) inserted = Desktop.LastInsertion;
            Status(ModeName(mode) + (pasted ? " · Pasted" : " · " + Desktop.Reason + " · Copy available"));
            if (!pasted && !Visible) tray.ShowBalloonTip(1600, "High Templar", statusText, ToolTipIcon.Info);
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
        state.PauseMs = Math.Clamp(Int(a, "pauseMs", state.PauseMs), 500, 5000);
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

    void ApplyCompact(bool compact)
    {
        if (compact == compacted && compact) return;
        if (compact)
        {
            restoreBounds = Bounds;
            var area = Screen.FromControl(this).WorkingArea;
            Size = new Size(Math.Min(820, area.Width), Math.Min(760, area.Height));
            compacted = true;
        }
        else if (compacted)
        {
            Bounds = restoreBounds;
            compacted = false;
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

    void ResizeStart()
    {
        GetWindowRect(Handle, out dragRect);
        GetCursorPos(out var point);
        dragX = point.X;
        dragY = point.Y;
    }

    void ResizeMove()
    {
        if (dragRect.Right == 0 || WindowState != FormWindowState.Normal) return;
        GetCursorPos(out var point);
        int width = Math.Max(MinimumSize.Width, dragRect.Right - dragRect.Left + (int)(point.X - dragX));
        int height = Math.Max(MinimumSize.Height, dragRect.Bottom - dragRect.Top + (int)(point.Y - dragY));
        SetWindowPos(Handle, 0, 0, 0, width, height, 0x0002 | 0x0004 | 0x0010);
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
        if (message.Msg == 0x0312 && message.WParam == 1)
        {
            _ = ToggleAsync();
            return;
        }
        base.WndProc(ref message);
    }

    async Task ToggleAsync()
    {
        if (busy || exiting) return;
        if (microphone != null) { await FinishAsync(); return; }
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
