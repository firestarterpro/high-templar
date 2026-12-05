using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HighTemplar.Engine;

namespace HighTemplar.Presentation;

public enum PaletteAction { ToggleRecord, PickSlot, Copy, Insert, Retransform, SelectMode, OpenCommandCenter, OpenLogs }

public sealed record PaletteItem(PaletteAction Action, string Section, string Title, string Detail, int Slot = 0, DictationMode? Mode = null)
{
    public string AutomationName => $"{Section}: {Title}. {Detail}".TrimEnd(' ', '.');
}

/// <summary>
/// Quick menu. Insert hides the palette and returns focus to the destination BEFORE calling the insert use case, because
/// TranscriptUseCases.InsertAsync captures whatever is foreground at call time and refuses when High Templar has focus.
/// </summary>
public sealed partial class PaletteViewModel : ObservableObject
{
    readonly IDictationActions dictation;
    readonly ITranscriptActions actions;
    readonly IPaletteHost host;
    readonly IDestinationFocus focus;
    readonly ICommandCenterHost center;
    readonly ILogsLocator logs;
    readonly IUiSettingsStore settings;

    public PaletteViewModel(IDictationActions dictation, RecentViewModel recent, ITranscriptActions actions, IPaletteHost host,
        IDestinationFocus focus, ICommandCenterHost center, ILogsLocator logs, IUiSettingsStore settings)
    {
        this.dictation = dictation; Recent = recent; this.actions = actions; this.host = host; this.focus = focus;
        this.center = center; this.logs = logs; this.settings = settings;
        dictation.StateChanged += _ => Rebuild();
    }

    public RecentViewModel Recent { get; }
    public ObservableCollection<PaletteItem> Items { get; } = [];
    [ObservableProperty] string status = "";
    [ObservableProperty] string holdIndicator = "";

    public async Task OpenAsync()
    {
        Status = "";
        await Recent.RefreshAsync();
        Rebuild();
    }

    void Rebuild()
    {
        bool rec = dictation.State is DictationState.Arming or DictationState.Listening;
        bool hold = dictation.ActiveStyle == RecordingStyle.Hold;
        HoldIndicator = hold ? "Hold-to-talk is active: release the key to stop." :
            settings.Load().Style == RecordingStyle.Hold ? "Hold-to-talk: hold the hotkey to record." : "";
        Items.Clear();
        Items.Add(new(PaletteAction.ToggleRecord, "Record", rec ? "Stop recording" : "Start recording", rec ? "Listening now" : "Idle"));
        foreach (var c in Recent.Cards)
            Items.Add(new(PaletteAction.PickSlot, "Recent", $"{c.Slot}  {c.ModeName}", c.Preview, c.Slot));
        string sel = Recent.Selected is { } s ? $"transcript {s.Slot}" : "no transcript";
        Items.Add(new(PaletteAction.Copy, "Selected", "Copy", sel));
        Items.Add(new(PaletteAction.Insert, "Selected", "Insert", sel + "; the palette closes first"));
        Items.Add(new(PaletteAction.Retransform, "Selected", "Retransform", sel));
        foreach (var m in dictation.ListModes())
            Items.Add(new(PaletteAction.SelectMode, "Mode", m.Name, m.IsCurrent ? "Current mode" : "", Mode: m.Mode));
        Items.Add(new(PaletteAction.OpenCommandCenter, "Open", "Command Center", ""));
        Items.Add(new(PaletteAction.OpenLogs, "Open", "Logs folder", ""));
    }

    /// <summary>Keys 1 to 3.</summary>
    public async Task PickSlotAsync(int slot)
    {
        if (await Recent.PickSlotAsync(slot)) Rebuild();
    }

    public async Task ExecuteAsync(PaletteItem item)
    {
        switch (item.Action)
        {
            case PaletteAction.ToggleRecord: await ToggleRecordAsync(); break;
            case PaletteAction.PickSlot: await PickSlotAsync(item.Slot); break;
            case PaletteAction.Copy: await CopySelectedAsync(); break;
            case PaletteAction.Insert: await InsertSelectedAsync(); break;
            case PaletteAction.Retransform: await RetransformSelectedAsync(); break;
            case PaletteAction.SelectMode: dictation.SelectMode(item.Mode!.Value); Rebuild(); Status = $"Mode: {item.Title}"; break;
            case PaletteAction.OpenCommandCenter: host.Hide(); center.Show(); break;
            case PaletteAction.OpenLogs: logs.Open(); break;
        }
    }

    public async Task ToggleRecordAsync()
    {
        // Close first so the recording captures the destination, not the palette.
        host.Hide();
        await focus.ReturnAsync();
        var r = await dictation.ToggleAsync();
        if (!r.Ok) Status = ReasonText.Describe(r.Reason);
    }

    public async Task CopySelectedAsync()
    {
        if (Recent.Selected is not { } c) { Status = "No transcript selected."; return; }
        var r = await actions.CopyAsync(c.Id);
        Status = r.Ok ? "Copied." : ReasonText.Describe(r.Reason);
    }

    public async Task InsertSelectedAsync()
    {
        if (Recent.Selected is not { } c) { Status = "No transcript selected."; return; }
        host.Hide();
        await focus.ReturnAsync();
        var r = await actions.InsertAsync(c.Id);
        Status = r.Ok ? "Insert requested." : ReasonText.Describe(r.Reason);
    }

    public async Task RetransformSelectedAsync()
    {
        if (Recent.Selected is not { } c) { Status = "No transcript selected."; return; }
        var r = await actions.RetransformAsync(c.Id);
        Status = r.Ok ? "Rewritten." : ReasonText.Describe(r.Reason);
        await Recent.RefreshAsync();
        Rebuild();
    }

    [RelayCommand] public void Close() => host.Hide();
}
