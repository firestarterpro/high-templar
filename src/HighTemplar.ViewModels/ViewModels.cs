using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using HighTemplar.Application;
using HighTemplar.Engine;

namespace HighTemplar.ViewModels;

/// <summary>UI-free view models: every behavior of the WinUI screens that can be tested without Windows lives here.</summary>
public abstract class ObservableBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new(name));
        return true;
    }
}

/// <summary>What the view models need from dictation and takes. Adapters over the real application services are below.</summary>
public interface IDictationControl
{
    DictationState State { get; }
    /// <summary>Raised when dictation changes state (hold release, silence stop, failure). Optional: sources without it rely on explicit refreshes.</summary>
    event Action? StateChanged { add { } remove { } }
    IReadOnlyList<ModeInfo> ListModes();
    void SelectMode(DictationMode mode);
    Task ToggleAsync();
    Task CancelAsync();
}

public interface ITakeActions
{
    Task<IReadOnlyList<TranscriptSummary>> ListAsync();
    Task<string> CopyAsync(Guid id, bool raw);
    Task<string> InsertAsync(Guid id, bool raw);
}

public sealed class DictationControlAdapter : IDictationControl
{
    readonly DictationService service;
    public event Action? StateChanged;
    public DictationControlAdapter(DictationService service)
    {
        this.service = service;
        service.StateChanged += _ => StateChanged?.Invoke();
    }
    public DictationState State => service.State;
    public IReadOnlyList<ModeInfo> ListModes() => service.ListModes();
    public void SelectMode(DictationMode mode) => service.SelectMode(mode);
    public async Task ToggleAsync() => await service.ToggleAsync();
    public async Task CancelAsync() => await service.CancelAsync();
}

public sealed class TakeActionsAdapter(TranscriptUseCases use) : ITakeActions
{
    public Task<IReadOnlyList<TranscriptSummary>> ListAsync() => use.ListAsync();
    public async Task<string> CopyAsync(Guid id, bool raw) => Describe(await use.CopyAsync(id, raw));
    public async Task<string> InsertAsync(Guid id, bool raw) => Describe(await use.InsertAsync(id, raw));
    static string Describe(Result<InsertionResult> r) =>
        !r.Ok ? (r.Message.Length > 0 ? r.Message : r.Reason.ToString())
        : r.Value!.Message.Length > 0 ? r.Value.Message : r.Value.Outcome.ToString();
}

/// <summary>Passive HUD: shows state only. It never takes focus (HudWindowStyle) and has no input of its own.</summary>
public sealed class HudViewModel : ObservableBase
{
    DictationState state;
    public DictationState State { get => state; set { if (Set(ref state, value)) { Raise(nameof(Label)); Raise(nameof(IsVisible)); } } }
    public bool IsVisible => state is not DictationState.Idle;
    public string Label => state switch
    {
        DictationState.Arming => "Getting ready",
        DictationState.Listening or DictationState.Segmenting => "Listening",
        DictationState.Transcribing => "Transcribing",
        DictationState.Transforming => "Rewriting",
        DictationState.Inserting => "Inserting",
        DictationState.Completed => "Done",
        DictationState.Failed => "Needs attention",
        _ => ""
    };
}

public sealed class UsageMeterViewModel : ObservableBase
{
    UsageSnapshot snap = new(default, 0, 0, 0, 0, 0, 0, 0, 0, false, false);
    public void Update(UsageSnapshot s) { snap = s; foreach (var n in new[] { nameof(AudioPercent), nameof(TextTokenPercent), nameof(TextRequestPercent), nameof(Warn), nameof(AtCap), nameof(Summary) }) Raise(n); }
    public double AudioPercent => Math.Round(snap.AudioFraction * 100);
    public double TextTokenPercent => Math.Round(snap.TextTokenFraction * 100);
    public double TextRequestPercent => Math.Round(snap.TextRequestFraction * 100);
    public bool Warn => snap.Warn;
    public bool AtCap => snap.AtCap;
    public string Summary => AtCap ? "Daily cap reached: rules and offline only" : Warn ? "Close to today's cap" : "Within today's caps";
}

public sealed class CommandCenterViewModel(IDictationControl dictation, ITakeActions takes, IUsageMeter meter, ISettingsSource settings) : ObservableBase
{
    public ObservableCollection<ModeInfo> Modes { get; } = [];
    public ObservableCollection<TranscriptSummary> Takes { get; } = [];
    public UsageMeterViewModel Usage { get; } = new();
    public HudViewModel Hud { get; } = new();

    string status = "Ready";
    public string Status { get => status; private set => Set(ref status, value); }
    ModeInfo? current;
    public ModeInfo? CurrentMode { get => current; private set => Set(ref current, value); }

    public async Task RefreshAsync()
    {
        Modes.Clear();
        foreach (var m in dictation.ListModes()) Modes.Add(m);
        CurrentMode = Modes.FirstOrDefault(m => m.IsCurrent);
        Takes.Clear();
        foreach (var t in await takes.ListAsync()) Takes.Add(t);
        Usage.Update(meter.Snapshot(settings.Current.Caps));
        Hud.State = dictation.State;
    }

    /// <summary>Follows dictation state changes that no button caused (hold release, silence stop) so the HUD stays truthful. Call once from the host.</summary>
    public void Attach() => dictation.StateChanged += () => Hud.State = dictation.State;

    public void ReportStatus(string text) => Status = text;
    public async Task SelectModeAsync(DictationMode mode) { dictation.SelectMode(mode); await RefreshAsync(); Status = $"Mode: {CurrentMode?.Name}"; }
    public async Task ToggleAsync() { await dictation.ToggleAsync(); await RefreshAsync(); Status = Hud.Label.Length > 0 ? Hud.Label : "Ready"; }
    public async Task CancelAsync() { await dictation.CancelAsync(); await RefreshAsync(); Status = "Cancelled"; }
    public async Task CopyTakeAsync(Guid id, bool raw = false) => Status = await takes.CopyAsync(id, raw);
    public async Task InsertTakeAsync(Guid id, bool raw = false) => Status = await takes.InsertAsync(id, raw);
}

/// <summary>Invocation palette: fuzzy-ish filter over modes and fixed actions. Pure, so it is unit tested.</summary>
public sealed record PaletteItem(string Title, string Kind, DictationMode? Mode = null, string? Action = null);

public sealed class PaletteViewModel(IDictationControl dictation, ITakeActions? takes = null)
{
    static readonly PaletteItem[] Actions =
    [
        new("Start or stop dictation", "Action", Action: "toggle"),
        new("Cancel dictation", "Action", Action: "cancel"),
        new("Copy last take", "Action", Action: "copy-last"),
        new("Insert last take", "Action", Action: "insert-last"),
        new("Open Settings", "Action", Action: "settings"),
        new("Recover a take", "Action", Action: "recovery"),
        new("Open diagnostics", "Action", Action: "diagnostics"),
    ];

    /// <summary>Raised for actions that open a window; the host decides how.</summary>
    public event Action<string>? Navigate;

    public IReadOnlyList<PaletteItem> Search(string query)
    {
        var all = dictation.ListModes().Select(m => new PaletteItem($"Mode: {m.Name}", "Mode", m.Mode)).Concat(Actions).ToList();
        var terms = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0) return all;
        return all.Where(i => terms.All(t => i.Title.Contains(t, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    /// <summary>Runs the item and returns a short status line. Insert-last is refused here only when there is no take; target checks stay in the insertion path.</summary>
    public async Task<string> ExecuteAsync(PaletteItem item)
    {
        if (item.Mode is { } m) { dictation.SelectMode(m); return $"Mode: {item.Title.Replace("Mode: ", "")}"; }
        switch (item.Action)
        {
            case "toggle": await dictation.ToggleAsync(); return "Toggled dictation";
            case "cancel": await dictation.CancelAsync(); return "Cancelled";
            case "copy-last":
            case "insert-last":
            {
                if (takes is null) return "Takes are not available.";
                var list = await takes.ListAsync();
                if (list.Count == 0) return "No takes yet.";
                var id = list[0].Id;
                return item.Action == "copy-last" ? await takes.CopyAsync(id, false) : await takes.InsertAsync(id, false);
            }
            case "settings" or "recovery" or "diagnostics": Navigate?.Invoke(item.Action); return "";
            default: return "";
        }
    }
}
