using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace HighTemplar;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--self-test")) return Verification.Run();
        using var singleton = new Mutex(true, @"Local\HighTemplar-Toolbar", out bool first);
        if (!first) return 0;
        ApplicationConfiguration.Initialize();
        try { Application.Run(new Toolbar()); }
        catch (Exception) { MessageBox.Show("High Templar could not open its local settings. Check access to its Local AppData folder.", "High Templar"); return 1; }
        return 0;
    }
}

sealed class Toolbar : Form
{
    readonly StateStore store = StateStore.ForUser();
    readonly State state;
    readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false });
    readonly Groq groq;
    readonly Label status = new() { AutoSize = true, MaximumSize = new Size(485, 0) };
    readonly ComboBox modes = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
    readonly CheckBox auto = new() { Text = "Auto Mode", AutoSize = true };
    readonly TrackBar learn = new() { Minimum = 0, Maximum = 3, TickStyle = TickStyle.BottomRight, Width = 95, Height = 32, AutoSize = false };
    readonly Label level = new() { AutoSize = true };
    readonly NotifyIcon tray;
    readonly Timer limit = new() { Interval = Microphone.Seconds * 1000 };
    readonly Timer expiry = new() { Interval = 60_000 };
    readonly Button copy = new() { Text = "Copy transcript", AutoSize = true, Enabled = false };
    Microphone? microphone;
    Target? target;
    Entry? latest;
    string? result;
    DateTimeOffset captured;
    uint clipboard;
    bool busy, exiting, hotkey, syncingMode;
    bool settingsOpen;

    public Toolbar()
    {
        state = store.Load();
        groq = new(http);
        Text = "High Templar";
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(Screen.PrimaryScreen!.WorkingArea.Right - 520, Screen.PrimaryScreen.WorkingArea.Top + 25);

        modes.DataSource = Enum.GetValues<Mode>().Select(ModeName).ToArray();
        modes.SelectedIndex = (int)state.Last;
        auto.Checked = state.Auto;
        learn.Value = (int)state.Learning;
        level.Text = state.Learning.ToString();
        learn.AccessibleName = "Learning level";
        modes.AccessibleName = "Dictation mode";
        modes.SelectionChangeCommitted += (_, _) =>
        {
            if (syncingMode) return;
            state.Last = (Mode)modes.SelectedIndex;
            auto.Checked = false;
            state.Auto = false;
            Save();
        };
        auto.CheckedChanged += (_, _) => { state.Auto = auto.Checked; Save(); };
        learn.ValueChanged += (_, _) => { state.Learning = (Level)learn.Value; level.Text = state.Learning.ToString(); Save(); };
        copy.Click += (_, _) => Copy(result);
        var history = Button("History / Convert", () => OpenHistory());
        var syntax = Button("Syntax", () => OpenSyntax());
        var settings = Button("Settings", OpenSettings);
        var panel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Padding = new Padding(9), WrapContents = false, Dock = DockStyle.Fill };
        panel.Controls.Add(Row(modes, auto, learn, level));
        panel.Controls.Add(Row(copy, history, syntax, settings));
        panel.Controls.Add(status);
        Controls.Add(panel);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Show toolbar", null, (_, _) => Reveal());
        menu.Items.Add("Copy transcript", null, (_, _) => Copy(result));
        menu.Items.Add("Exit", null, (_, _) => { exiting = true; Close(); });
        tray = new NotifyIcon { Text = "High Templar", Icon = SystemIcons.Application, Visible = true, ContextMenuStrip = menu };
        tray.DoubleClick += (_, _) => Reveal();
        limit.Tick += async (_, _) => await Finish();
        expiry.Tick += (_, _) => Expire();
        Expire();
        expiry.Start();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        hotkey = RegisterHotKey(Handle, 1, 0x4000, (uint)state.Shortcut);
        Status(!hotkey ? $"{state.Shortcut} is in use. Change the shortcut in Settings." : Ready());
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
            _ = Toggle();
            return;
        }
        base.WndProc(ref message);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
        exiting = true;
        limit.Dispose();
        expiry.Dispose();
        microphone?.Dispose();
        tray.Dispose();
        http.Dispose();
        base.OnFormClosing(e);
    }

    async Task Toggle()
    {
        if (settingsOpen || busy || exiting) return;
        if (microphone != null) { await Finish(); return; }
        if (state.Key.Length == 0) { Status("Add a Groq API key in Settings."); Reveal(); OpenSettings(); return; }
        try
        {
            target = Target.Capture();
            clipboard = Desktop.ClipboardSequence();
            captured = DateTimeOffset.UtcNow;
            microphone = new();
            modes.Enabled = auto.Enabled = false;
            limit.Start();
            Status($"Recording · {state.Shortcut} to stop");
        }
        catch (Exception e) { Status(Error(e)); }
    }

    async Task Finish()
    {
        if (microphone is not { } recording) return;
        microphone = null;
        limit.Stop();
        busy = true;
        byte[]? audio = null;
        try
        {
            using (recording) audio = recording.Stop();
            Status("Transcribing…");
            string app = target?.App ?? "";
            string key = state.Key;
            var words = state.Relevant(app, Kind.Vocabulary).Concat(state.Relevant(app, Kind.Replacement)).Select(p => p.Value);
            string raw = await groq.Transcribe(audio, key, words);
            Array.Clear(audio);
            audio = null;
            if (exiting) return;
            var entry = new Entry(Guid.NewGuid(), captured, app, raw, []);
            state.History.Add(entry);
            latest = entry;
            result = raw;
            copy.Enabled = true;
            var mode = state.Select(raw, app);
            if (!state.Auto && app.Length > 0) state.Observe(Kind.AppMode, "", mode.ToString(), app);
            state.ObserveSpeech(raw, app);
            Save();
            string? fallback = null;
            if (mode != Mode.Raw)
            {
                Status($"Applying {ModeName(mode)}…");
                try
                {
                    result = await Convert(entry, mode, key, allowHidden: true);
                }
                catch (Exception e) { fallback = $"Raw transcript · {Error(e)}"; }
            }
            if (exiting || !state.History.Contains(entry)) return;
            state.Last = mode;
            syncingMode = true;
            modes.SelectedIndex = (int)mode;
            syncingMode = false;
            Save();
            bool pasted = await Desktop.Paste(target, result, clipboard, Handle);
            Status((fallback ?? ModeName(mode)) + (pasted ? " · Pasted" : " · Ready to copy"));
            if (!pasted && !Visible) tray.ShowBalloonTip(1600, "High Templar", status.Text, ToolTipIcon.Info);
        }
        catch (Exception e) { if (!exiting) Status(Error(e)); }
        finally
        {
            if (audio != null) Array.Clear(audio);
            busy = false;
            if (!exiting) modes.Enabled = auto.Enabled = true;
        }
    }

    async Task<string> Convert(Entry entry, Mode mode, string key, bool allowHidden = false)
    {
        if (mode != Mode.Raw && key.Length == 0) throw new InvalidOperationException("Add a Groq API key in Settings.");
        if (!allowHidden && !state.History.Contains(entry)) throw new InvalidOperationException("This entry has expired or was cleared.");
        var hints = state.Relevant(entry.App, Kind.Replacement)
            .Where(p => entry.Raw.Contains(p.Input, StringComparison.OrdinalIgnoreCase))
            .Concat(state.Relevant(entry.App, Kind.Formatting));
        string text = await groq.Transform(entry.Raw, mode, key, hints);
        if (!exiting && mode != Mode.Raw && state.History.Contains(entry))
        {
            entry.Versions.Add(new(mode, text));
            Save();
        }
        return text;
    }

    void OpenHistory()
    {
        Expire();
        using var dialog = new Form { Text = "High Templar History", ClientSize = new Size(685, 445), StartPosition = FormStartPosition.CenterParent };
        var entries = new ComboBox { Width = 510, DropDownStyle = ComboBoxStyle.DropDownList };
        var versions = new ComboBox { Width = 205, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Saved versions" };
        var conversion = new ComboBox { Width = 140, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Convert to mode" };
        conversion.DataSource = Enum.GetValues<Mode>().Select(ModeName).ToArray();
        conversion.SelectedIndex = (int)state.Last;
        var preview = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, AccessibleName = "Editable preview" };
        var note = new Label { AutoSize = true };
        Entry? selected = null;
        var shown = new List<Entry>();
        void LoadEntries()
        {
            shown = state.History.AsEnumerable().Reverse().ToList();
            entries.Items.Clear();
            foreach (var item in shown) entries.Items.Add($"{item.Captured.LocalDateTime:g} · {item.App} · {item.Raw.ReplaceLineEndings(" ")[..Math.Min(65, item.Raw.ReplaceLineEndings(" ").Length)]}");
            if (shown.Count > 0) entries.SelectedIndex = 0;
            else { selected = null; versions.Items.Clear(); preview.Clear(); }
        }
        void LoadVersions(Entry entry, int index = 0)
        {
            versions.Items.Clear();
            versions.Items.Add("Original transcript");
            foreach (var variant in entry.Versions) versions.Items.Add(ModeName(variant.Mode));
            versions.SelectedIndex = index;
        }
        entries.SelectedIndexChanged += (_, _) =>
        {
            selected = entries.SelectedIndex >= 0 ? shown[entries.SelectedIndex] : null;
            if (selected != null) LoadVersions(selected);
        };
        versions.SelectedIndexChanged += (_, _) =>
        {
            if (selected != null && versions.SelectedIndex >= 0)
                preview.Text = versions.SelectedIndex == 0 ? selected.Raw : selected.Versions[versions.SelectedIndex - 1].Text;
        };
        var convert = new Button { Text = "Convert original", AutoSize = true };
        convert.Click += async (_, _) =>
        {
            if (selected is not { } entry) return;
            convert.Enabled = false;
            note.Text = "Converting…";
            try
            {
                var mode = (Mode)conversion.SelectedIndex;
                await Convert(entry, mode, state.Key);
                if (!dialog.IsDisposed && selected == entry && state.History.Contains(entry))
                    LoadVersions(entry, mode == Mode.Raw ? 0 : entry.Versions.Count);
                if (!dialog.IsDisposed) note.Text = "Conversion ready";
            }
            catch (Exception e) { if (!dialog.IsDisposed) note.Text = Error(e); }
            finally { if (!dialog.IsDisposed) convert.Enabled = true; }
        };
        var saveEdit = Button("Save edit", () =>
        {
            if (selected is not { } entry || !state.History.Contains(entry) || string.IsNullOrWhiteSpace(preview.Text)) return;
            if (versions.SelectedIndex == 0) state.ObserveCorrection(entry.Raw, preview.Text, entry.App);
            Mode mode = versions.SelectedIndex <= 0 ? Mode.Raw : entry.Versions[versions.SelectedIndex - 1].Mode;
            entry.Versions.Add(new(mode, preview.Text));
            Save();
            LoadVersions(entry, entry.Versions.Count);
            note.Text = "Edit saved";
        });
        var paste = Button("Paste…", () =>
        {
            if (busy || microphone != null || preview.TextLength == 0 ||
                selected == null || !state.History.Contains(selected)) return;
            string text = preview.Text;
            dialog.Close();
            _ = PasteAfterFocus(text);
        });
        var clear = Button("Clear History", () =>
        {
            if (MessageBox.Show(dialog, "Clear all stored dictation history?", "High Templar", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            state.History.Clear();
            DropLatest();
            Save();
            LoadEntries();
        });
        var top = Row(entries, versions, conversion, convert, saveEdit, Button("Copy", () =>
        {
            if (selected != null && state.History.Contains(selected)) Copy(preview.Text);
        }), paste, clear, note);
        top.Dock = DockStyle.Top;
        top.MaximumSize = new Size(685, 0);
        top.WrapContents = true;
        dialog.Controls.Add(preview);
        dialog.Controls.Add(top);
        LoadEntries();
        EventHandler reload = (_, _) =>
        {
            if (shown.Any(entry => !state.History.Contains(entry))) LoadEntries();
        };
        expiry.Tick += reload;
        try { ShowDialog(dialog); }
        finally { expiry.Tick -= reload; }
    }

    async Task PasteAfterFocus(string text)
    {
        busy = true;
        uint sequence = Desktop.ClipboardSequence();
        try
        {
            Status("Focus the destination field now · pasting in 3 seconds");
            tray.ShowBalloonTip(2200, "High Templar", "Focus the destination field now", ToolTipIcon.Info);
            await Task.Delay(3000);
            if (exiting) return;
            bool pasted = await Desktop.Paste(Target.Capture(), text, sequence, Handle);
            if (!pasted) { result = text; copy.Enabled = true; }
            Status(pasted ? "Pasted" : "Ready to copy");
        }
        catch (Exception e) { if (!exiting) Status(Error(e)); }
        finally { busy = false; }
    }

    void OpenSyntax()
    {
        using var dialog = new Form { Text = "Personal syntax", ClientSize = new Size(610, 365), StartPosition = FormStartPosition.CenterParent };
        var list = new ListBox { Dock = DockStyle.Fill, AccessibleName = "Saved preferences" };
        var kind = new ComboBox { Width = 110, DropDownStyle = ComboBoxStyle.DropDownList, DataSource = Enum.GetValues<Kind>(), AccessibleName = "Preference type" };
        var edit = new TextBox { Width = 140, PlaceholderText = "Original phrase", AccessibleName = "Original phrase", Enabled = false };
        var value = new TextBox { Width = 140, PlaceholderText = "Preferred value", AccessibleName = "Preferred value" };
        var scope = new TextBox { Width = 120, PlaceholderText = "App or blank for all", AccessibleName = "Application scope" };
        var pinned = new CheckBox { Text = "Pinned", AutoSize = true, Checked = true };
        var appMode = new ComboBox { Width = 140, DropDownStyle = ComboBoxStyle.DropDownList, DataSource = Enum.GetValues<Mode>(), Visible = false };
        var note = new Label { AutoSize = true };
        kind.SelectedIndexChanged += (_, _) =>
        {
            appMode.Visible = (Kind)kind.SelectedItem! == Kind.AppMode;
            value.Visible = !appMode.Visible;
            edit.Enabled = (Kind)kind.SelectedItem! == Kind.Replacement;
        };
        void RefreshList() { list.Items.Clear(); list.Items.AddRange(state.Preferences.Cast<object>().ToArray()); }
        list.SelectedIndexChanged += (_, _) =>
        {
            if (list.SelectedItem is not Preference p) return;
            kind.SelectedItem = p.Kind;
            edit.Text = p.Input;
            value.Text = p.Value;
            scope.Text = p.Scope;
            pinned.Checked = p.Pinned;
            if (Enum.TryParse<Mode>(p.Value, out var m)) appMode.SelectedItem = m;
        };
        void Update(bool teach)
        {
            var type = (Kind)kind.SelectedItem!;
            string from = type == Kind.Replacement ? edit.Text.Trim() : "";
            string to = type == Kind.AppMode ? appMode.SelectedItem!.ToString()! : value.Text.Trim();
            string app = scope.Text.Trim().ToLowerInvariant();
            if (to.Length is 0 or > 150 || from.Length > 150 || app.Length > 80 ||
                type == Kind.Replacement && from.Length == 0 || type == Kind.AppMode && app.Length == 0)
            { note.Text = "Enter a valid value. Replacements need an original phrase and app modes need a scope."; return; }
            if (teach)
            {
                if (state.Learning == Level.Off) { note.Text = "Set learning to Low or higher to teach."; return; }
                state.Observe(type, from, to, app, teach: true);
            }
            else if (list.SelectedItem is Preference p)
                state.Preferences[state.Preferences.IndexOf(p)] = p with { Kind = type, Input = from, Value = to, Scope = app, Pinned = pinned.Checked };
            else { note.Text = "Select an entry to edit or use Teach."; return; }
            Save();
            RefreshList();
            note.Text = "Saved";
        }
        var top = Row(kind, edit, value, appMode, scope, pinned);
        top.Dock = DockStyle.Top;
        top.WrapContents = true;
        top.MaximumSize = new Size(610, 0);
        var bottom = Row(Button("Teach", () => Update(true)), Button("Save changes", () => Update(false)),
            Button("Remove", () =>
            {
                if (list.SelectedItem is Preference p) { state.Preferences.Remove(p); Save(); RefreshList(); }
            }), Button("Clear syntax", () =>
            {
                if (MessageBox.Show(dialog, "Clear all saved syntax and mode preferences?", "High Templar", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                state.Preferences.Clear(); Save(); RefreshList();
            }), note);
        bottom.Dock = DockStyle.Bottom;
        dialog.Controls.Add(list);
        dialog.Controls.Add(top);
        dialog.Controls.Add(bottom);
        RefreshList();
        ShowDialog(dialog);
    }

    void OpenSettings()
    {
        if (settingsOpen) return;
        using var dialog = new Form { Text = "High Templar Settings", ClientSize = new Size(495, 205), StartPosition = FormStartPosition.CenterParent };
        var key = new TextBox { UseSystemPasswordChar = true, Width = 300, PlaceholderText = state.Key.Length > 0 ? "Key saved · enter a replacement" : "Paste your Groq API key", AccessibleName = "Groq API key" };
        var shortcut = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, DataSource = Enumerable.Range((int)Keys.F1, 12).Select(v => (Keys)v).Where(k => k != Keys.F12).ToArray(), SelectedItem = state.Shortcut };
        var note = new Label { AutoSize = true, MaximumSize = new Size(450, 0), Text = "Groq receives recordings and text needed for the selected mode." };
        var remove = new CheckBox { Text = "Remove saved key", AutoSize = true };
        var save = Button("Save", () =>
        {
            var chosen = (Keys)shortcut.SelectedItem!;
            if (chosen != state.Shortcut || !hotkey)
            {
                if (hotkey) UnregisterHotKey(Handle, 1);
                if (!RegisterHotKey(Handle, 1, 0x4000, (uint)chosen))
                {
                    hotkey = RegisterHotKey(Handle, 1, 0x4000, (uint)state.Shortcut);
                    note.Text = $"{chosen} is already assigned. Choose another function key.";
                    return;
                }
                hotkey = true;
                state.Shortcut = chosen;
            }
            if (remove.Checked) state.Key = "";
            else if (key.Text.Trim().Length > 0) state.Key = key.Text.Trim();
            if (Save()) { Status(Ready()); dialog.Close(); }
        });
        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill, Padding = new Padding(12) };
        stack.Controls.Add(Row(new Label { Text = "Groq API key", AutoSize = true }, key));
        stack.Controls.Add(Row(new Label { Text = "Global shortcut", AutoSize = true }, shortcut, remove, save));
        stack.Controls.Add(note);
        dialog.Controls.Add(stack);
        ShowDialog(dialog);
    }

    void ShowDialog(Form dialog)
    {
        settingsOpen = true;
        try { dialog.ShowDialog(this); }
        finally { settingsOpen = false; }
    }

    void DropLatest() { latest = null; result = null; copy.Enabled = false; }
    void Expire()
    {
        if (state.Purge(DateTimeOffset.UtcNow))
        {
            if (latest != null && !state.History.Contains(latest)) DropLatest();
            Save();
        }
    }

    void Copy(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try { Clipboard.SetText(text); Status("Copied"); }
        catch (ExternalException) { Status("Clipboard is in use. Try Copy again."); }
    }

    bool Save()
    {
        try { store.Save(state); return true; }
        catch (Exception) { Status("Could not save protected local state."); return false; }
    }

    void Reveal() { Show(); Activate(); }
    void Status(string message) => status.Text = message;
    string Ready() => state.Key.Length == 0 ? "Add a Groq API key in Settings" : $"Ready · {state.Shortcut} to dictate";
    static string Error(Exception error) => error switch
    {
        OperationCanceledException => "Request timed out.",
        HttpRequestException => "Could not connect to Groq.",
        InvalidOperationException => error.Message,
        _ => "The operation failed."
    };

    static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false };
        row.Controls.AddRange(controls);
        return row;
    }

    static Button Button(string title, Action action)
    {
        var button = new Button { AutoSize = true, Text = title };
        button.Click += (_, _) => action();
        return button;
    }

    internal static string ModeName(Mode mode) => mode switch
    {
        Mode.PlainEnglish => "Plain English", Mode.LlmLowUsage => "LLM Low Usage", Mode.PromptBuilder => "Prompt Builder",
        _ => mode.ToString()
    };

    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint handle, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint handle, int id);
}
