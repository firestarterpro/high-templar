using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HighTemplar.Application;
using HighTemplar.Engine;

namespace HighTemplar.Presentation;

/// <summary>One transcript with its actions. Every action calls a use case and reports a readable result.</summary>
public sealed partial class TranscriptCardViewModel : ObservableObject
{
    readonly ITranscriptActions actions;
    readonly Action<string>? report;
    readonly Func<Task>? refresh;

    public TranscriptCardViewModel(Transcript t, int slot, ITranscriptActions actions, Action<string>? report = null, Func<Task>? refresh = null)
    {
        Id = t.Id; Slot = slot; Captured = t.Captured; Mode = t.Mode;
        RawText = t.RawText; TransformedText = t.TransformedText ?? "";
        TargetApp = t.TargetApp;
        TransformNote = t.Transform == TransformOutcome.Failed ? ReasonText.Describe(t.TransformReason) : "";
        this.actions = actions; this.report = report; this.refresh = refresh;
    }

    public Guid Id { get; }
    public int Slot { get; }
    public DateTimeOffset Captured { get; }
    public DictationMode Mode { get; }
    public string RawText { get; }
    public string TransformedText { get; }
    public string TargetApp { get; }
    public string TransformNote { get; }
    public string ModeName => ModeCatalog.Get(Mode).Name;
    public string Title => $"{(Slot > 0 ? Slot + "  " : "")}{ModeName}  {Captured.ToLocalTime():g}";
    public string Preview => Truncate(string.IsNullOrEmpty(TransformedText) ? RawText : TransformedText, 140);
    public static string Truncate(string s, int n) => s.Length <= n ? s : s[..n].TrimEnd() + "…";

    void Say(string msg) => report?.Invoke(msg);

    [RelayCommand]
    public async Task CopyAsync()
    {
        var r = await actions.CopyAsync(Id);
        Say(r.Ok ? "Copied." : ReasonText.Describe(r.Reason));
    }

    [RelayCommand]
    public async Task InsertAgainAsync()
    {
        var r = await actions.InsertAsync(Id);
        Say(r.Ok ? (r.Value!.Outcome == InsertionOutcome.Confirmed ? "Inserted." : r.Value.Outcome == InsertionOutcome.CopiedOnly ? "Copied only." : "Sent, not confirmed.")
                 : ReasonText.Describe(r.Reason));
    }

    [RelayCommand]
    public async Task RetransformAsync()
    {
        var r = await actions.RetransformAsync(Id);
        Say(r.Ok ? "Rewritten." : ReasonText.Describe(r.Reason));
        if (refresh is not null) await refresh();
    }

    public async Task AssignModeAsync(DictationMode mode)
    {
        var r = await actions.AssignModeAsync(Id, mode);
        Say(r.Ok ? $"Mode set to {ModeCatalog.Get(mode).Name}. Retransform to apply it." : ReasonText.Describe(r.Reason));
        if (refresh is not null) await refresh();
    }
}

/// <summary>The last three transcripts. Never holds more than <see cref="RecentTranscripts.Capacity"/>.</summary>
public sealed partial class RecentViewModel : ObservableObject
{
    readonly ITranscriptReader reader;
    readonly ITranscriptActions actions;
    readonly IUiThread ui;

    public RecentViewModel(ITranscriptReader reader, ITranscriptActions actions, IDictationActions dictation, IUiThread ui)
    {
        this.reader = reader; this.actions = actions; this.ui = ui;
        dictation.TakeCompleted += take => ui.Post(() => { _ = RefreshAsync(); });
    }

    public ObservableCollection<TranscriptCardViewModel> Cards { get; } = [];
    [ObservableProperty] TranscriptCardViewModel? selected;
    [ObservableProperty] string status = "";

    public async Task RefreshAsync()
    {
        var list = (await reader.RecentAsync(RecentTranscripts.Capacity)).Take(RecentTranscripts.Capacity).ToList();
        var keep = Selected?.Id;
        Cards.Clear();
        for (int i = 0; i < list.Count; i++) Cards.Add(new TranscriptCardViewModel(list[i], i + 1, actions, m => Status = m, RefreshAsync));
        Selected = Cards.FirstOrDefault(c => c.Id == keep) ?? Cards.FirstOrDefault();
    }

    /// <summary>Slot 1 is the newest. Returns false when the slot is empty.</summary>
    public async Task<bool> PickSlotAsync(int slot)
    {
        if (slot < 1 || slot > Cards.Count) return false;
        Selected = Cards[slot - 1];
        await actions.SelectSlotAsync(slot);
        return true;
    }
}

public sealed partial class HistoryViewModel : ObservableObject
{
    public const int Limit = 200;
    readonly ITranscriptReader reader;
    readonly ITranscriptActions actions;

    public HistoryViewModel(ITranscriptReader reader, ITranscriptActions actions) { this.reader = reader; this.actions = actions; }

    public ObservableCollection<TranscriptCardViewModel> Items { get; } = [];
    [ObservableProperty] TranscriptCardViewModel? selected;
    [ObservableProperty] string status = "";

    public async Task RefreshAsync()
    {
        var list = await reader.RecentAsync(Limit);
        var keep = Selected?.Id;
        Items.Clear();
        foreach (var t in list) Items.Add(new TranscriptCardViewModel(t, 0, actions, m => Status = m, RefreshAsync));
        Selected = Items.FirstOrDefault(c => c.Id == keep);
    }

    /// <summary>Deep link target: select the transcript, loading it if it is outside the list.</summary>
    public async Task FocusAsync(Guid id)
    {
        await RefreshAsync();
        Selected = Items.FirstOrDefault(c => c.Id == id);
        if (Selected is null) Status = ReasonText.Describe(ReasonCode.TranscriptNotFound);
    }
}
