using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HighTemplar.Application;
using HighTemplar.Engine;

namespace HighTemplar.Presentation;

public sealed partial class SessionViewModel : ObservableObject
{
    readonly IDictationActions dictation;
    readonly ITranscriptReader reader;
    readonly ITranscriptActions actions;
    readonly ITargetProbe probe;
    readonly IUiSettingsStore settings;
    readonly IUiThread ui;
    Guid? currentId;

    public SessionViewModel(IDictationActions dictation, ITranscriptReader reader, ITranscriptActions actions, ITargetProbe probe,
        IUiSettingsStore settings, IUiThread ui)
    {
        this.dictation = dictation; this.reader = reader; this.actions = actions; this.probe = probe; this.settings = settings; this.ui = ui;
        dictation.StateChanged += s => ui.Post(() => { StateText = Describe(s); OnPropertyChanged(nameof(IsRecording)); _ = RefreshAsync(); });
        dictation.TakeCompleted += t => ui.Post(() => { FailureText = t.Reason == ReasonCode.None ? "" : ReasonText.Describe(t.Reason); });
        StateText = Describe(dictation.State);
    }

    [ObservableProperty] string stateText = "";
    [ObservableProperty] string targetText = "Unknown";
    [ObservableProperty] string compatibilityText = "";
    [ObservableProperty] string modeText = "";
    [ObservableProperty] string rawText = "";
    [ObservableProperty] string transformedText = "";
    [ObservableProperty] string failureText = "";
    [ObservableProperty] string status = "";
    [ObservableProperty] bool hasTranscript;

    public bool IsRecording => dictation.State is DictationState.Arming or DictationState.Listening;

    public static string Describe(DictationState s) => s switch
    {
        DictationState.Idle => "Idle",
        DictationState.Arming => "Starting",
        DictationState.Listening => "Listening",
        DictationState.Segmenting => "Finishing a phrase",
        DictationState.Transcribing => "Transcribing",
        DictationState.Transforming => "Rewriting",
        DictationState.Inserting => "Inserting",
        DictationState.Completed => "Done",
        _ => "Failed"
    };

    public async Task RefreshAsync()
    {
        ModeText = dictation.ListModes().FirstOrDefault(m => m.IsCurrent)?.Name ?? "";
        var latest = (await reader.RecentAsync(1)).FirstOrDefault();
        currentId = latest?.Id;
        HasTranscript = latest is not null;
        RawText = latest?.RawText ?? "";
        TransformedText = latest?.TransformedText ?? "";
        if (latest is { Transform: TransformOutcome.Failed } && FailureText.Length == 0) FailureText = ReasonText.Describe(latest.TransformReason);
        try
        {
            var t = await probe.CurrentAsync();
            TargetText = t.AppLabel.Length > 0 ? t.AppLabel : "No destination";
            CompatibilityText = TargetCompatibility.Describe(t, settings.Load().ClipboardPolicy);
        }
        catch { TargetText = "Unknown"; CompatibilityText = "Destination could not be read."; }
    }

    [RelayCommand] public async Task ToggleAsync() { var r = await dictation.ToggleAsync(); if (!r.Ok) FailureText = ReasonText.Describe(r.Reason); }

    [RelayCommand]
    public async Task CopyAsync()
    {
        if (currentId is not { } id) return;
        var r = await actions.CopyAsync(id);
        Status = r.Ok ? "Copied." : ReasonText.Describe(r.Reason);
    }

    [RelayCommand]
    public async Task InsertAsync()
    {
        if (currentId is not { } id) return;
        var r = await actions.InsertAsync(id);
        Status = r.Ok ? "Insert requested." : ReasonText.Describe(r.Reason);
    }

    [RelayCommand]
    public async Task RetransformAsync()
    {
        if (currentId is not { } id) return;
        var r = await actions.RetransformAsync(id);
        FailureText = r.Ok ? "" : ReasonText.Describe(r.Reason);
        Status = r.Ok ? "Rewritten." : "";
        await RefreshAsync();
    }

    /// <summary>Retry: rewrite again when a transcript exists and its rewrite failed, otherwise start a new recording.</summary>
    [RelayCommand]
    public async Task RetryAsync()
    {
        if (currentId is { } id && FailureText.Length > 0 && HasTranscript) await RetransformAsync();
        else await ToggleAsync();
    }
}

public sealed record EnumChoice<T>(T Value, string Label);

public sealed partial class SettingsViewModel : ObservableObject
{
    readonly IUiSettingsStore store;
    readonly IHotkeyService hotkeys;

    public SettingsViewModel(IUiSettingsStore store, IMicrophoneCatalog mics, IHotkeyService hotkeys)
    {
        this.store = store; this.hotkeys = hotkeys;
        Microphones = new(mics.Devices());
        Styles = Enum.GetValues<RecordingStyle>().Select(v => new EnumChoice<RecordingStyle>(v, OptionText.Style(v))).ToList();
        InsertChoices = Enum.GetValues<InsertPreference>().Select(v => new EnumChoice<InsertPreference>(v, OptionText.Insert(v))).ToList();
        ClipboardChoices = Enum.GetValues<ClipboardPolicy>().Select(v => new EnumChoice<ClipboardPolicy>(v, OptionText.Clipboard(v))).ToList();
        Profiles = AppProfiles.Defaults.Select(p => new AppProfileRow(p.ProcessName, p.Class.ToString(), p.Chord.ToString(), p.Note)).ToList();
        Load();
    }

    public ObservableCollection<string> Microphones { get; }
    public IReadOnlyList<EnumChoice<RecordingStyle>> Styles { get; }
    public IReadOnlyList<EnumChoice<InsertPreference>> InsertChoices { get; }
    public IReadOnlyList<EnumChoice<ClipboardPolicy>> ClipboardChoices { get; }
    public IReadOnlyList<AppProfileRow> Profiles { get; }

    [ObservableProperty] bool useOffline;
    [ObservableProperty] string inputDevice = "";
    [ObservableProperty] string shortcut = "F9";
    [ObservableProperty] EnumChoice<RecordingStyle>? style;
    [ObservableProperty] EnumChoice<InsertPreference>? insert;
    [ObservableProperty] EnumChoice<ClipboardPolicy>? clipboard;
    [ObservableProperty] bool hasApiKey;
    /// <summary>Write-only: cleared after saving, never filled from storage.</summary>
    [ObservableProperty] string newApiKey = "";
    [ObservableProperty] string status = "";

    public string ProviderLabel => OptionText.Provider(UseOffline);

    public void Load()
    {
        var s = store.Load();
        UseOffline = s.UseOffline; InputDevice = s.InputDevice; Shortcut = s.Shortcut; HasApiKey = s.HasApiKey;
        Style = Styles.First(c => c.Value == s.Style);
        Insert = InsertChoices.First(c => c.Value == s.InsertPreference);
        Clipboard = ClipboardChoices.First(c => c.Value == s.ClipboardPolicy);
        NewApiKey = "";
    }

    [RelayCommand]
    public void Save()
    {
        var reg = hotkeys.Register(Shortcut);
        if (!reg.Ok) { Status = $"Hotkey not saved: {reg.Message}"; return; }
        store.Save(new UiSettings
        {
            UseOffline = UseOffline, InputDevice = InputDevice, Shortcut = Shortcut,
            Style = Style?.Value ?? RecordingStyle.Tap, InsertPreference = Insert?.Value ?? InsertPreference.InsertRawOnTransformFailure,
            ClipboardPolicy = Clipboard?.Value ?? ClipboardPolicy.KeepDictatedText
        }, string.IsNullOrWhiteSpace(NewApiKey) ? null : NewApiKey.Trim());
        Load();
        Status = "Saved.";
    }

    [RelayCommand]
    public void RemoveKey()
    {
        store.Save(store.Load(), "");
        Load();
        Status = "API key removed.";
    }
}

public sealed record AppProfileRow(string Process, string Kind, string PasteChord, string Note);

/// <summary>Reads recent typed events back from the JSON-lines logs (read-only, shared access, newest last).</summary>
public sealed class JsonLinesDiagnosticsReader(string directory) : IDiagnosticsReader
{
    static readonly JsonSerializerOptions Options = new() { Converters = { new JsonStringEnumConverter() }, PropertyNameCaseInsensitive = true };

    public IReadOnlyList<DiagnosticEvent> Recent(int count)
    {
        var result = new List<DiagnosticEvent>();
        if (!Directory.Exists(directory)) return result;
        foreach (var file in new DirectoryInfo(directory).GetFiles("diagnostics-*.jsonl").OrderByDescending(f => f.LastWriteTimeUtc))
        {
            var lines = new List<string>();
            try
            {
                using var fs = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var sr = new StreamReader(fs);
                while (sr.ReadLine() is { } l) if (l.Length > 0) lines.Add(l);
            }
            catch { continue; }
            for (int i = lines.Count - 1; i >= 0 && result.Count < count; i--)
            {
                try { if (JsonSerializer.Deserialize<DiagnosticEvent>(lines[i], Options) is { } e) result.Add(e); } catch { }
            }
            if (result.Count >= count) break;
        }
        result.Reverse();
        return result;
    }
}

public sealed record DiagnosticRow(string Time, string Kind, string Detail);

public sealed partial class DiagnosticsViewModel : ObservableObject
{
    readonly IDiagnosticsReader reader;
    readonly ILogsLocator logs;

    public DiagnosticsViewModel(IDiagnosticsReader reader, ILogsLocator logs) { this.reader = reader; this.logs = logs; }

    public ObservableCollection<DiagnosticRow> Rows { get; } = [];
    [ObservableProperty] string status = "";

    [RelayCommand]
    public void Refresh()
    {
        Rows.Clear();
        foreach (var e in reader.Recent(200).Reverse()) Rows.Add(ToRow(e));
        Status = Rows.Count == 0 ? "No events yet." : $"{Rows.Count} recent events (newest first).";
    }

    [RelayCommand] public void OpenLogs() => logs.Open();

    public static DiagnosticRow ToRow(DiagnosticEvent e)
    {
        var parts = new List<string>();
        if (e.FromState is { } f && e.ToState is { } t) parts.Add($"{f} to {t}");
        if (e.Provider != ProviderId.None) parts.Add($"provider {e.Provider}");
        if (e.RetryCount > 0) parts.Add($"retries {e.RetryCount}");
        if (e.Insertion != InsertionOutcome.NotAttempted) parts.Add($"insertion {e.Insertion}");
        if (e.Outcome is { } o) parts.Add($"outcome {o}");
        if (e.Reason != ReasonCode.None) parts.Add(ReasonText.Describe(e.Reason));
        return new(e.Timestamp.ToLocalTime().ToString("HH:mm:ss"), e.Kind.ToString(), string.Join("; ", parts));
    }
}

/// <summary>Navigation state for the Command Center, driven by the menu and by deep links.</summary>
public sealed partial class ShellViewModel : ObservableObject
{
    public ShellViewModel(RecentViewModel recent, HistoryViewModel history, SessionViewModel session, SettingsViewModel settings,
        DiagnosticsViewModel diagnostics, DeepLinkRouter links)
    {
        Recent = recent; History = history; Session = session; Settings = settings; Diagnostics = diagnostics;
        links.Requested += async l => await NavigateAsync(l);
    }

    public RecentViewModel Recent { get; }
    public HistoryViewModel History { get; }
    public SessionViewModel Session { get; }
    public SettingsViewModel Settings { get; }
    public DiagnosticsViewModel Diagnostics { get; }

    [ObservableProperty] CommandCenterPage page = CommandCenterPage.Session;

    public async Task NavigateAsync(DeepLink link) => await NavigateAsync(link.Page, link.TranscriptId);

    public async Task NavigateAsync(CommandCenterPage target, Guid? transcriptId = null)
    {
        switch (target)
        {
            case CommandCenterPage.Session: await Session.RefreshAsync(); break;
            case CommandCenterPage.Recent: await Recent.RefreshAsync(); break;
            case CommandCenterPage.History:
                if (transcriptId is { } id) await History.FocusAsync(id); else await History.RefreshAsync();
                break;
            case CommandCenterPage.Diagnostics: Diagnostics.Refresh(); break;
        }
        Page = target;
    }
}
