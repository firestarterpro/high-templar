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
    /// <summary>Raised on whatever thread finished a take, whether it was pasted, held or failed.</summary>
    event Action<TakeResult>? TakeFinished { add { } remove { } }
    /// <summary>Raised when a session ends. Used to explain sessions that produced no take.</summary>
    event Action<SessionResult>? SessionFinished { add { } remove { } }
    IReadOnlyList<ModeInfo> ListModes();
    void SelectMode(DictationMode mode);
    Task ToggleAsync();
    /// <summary>
    /// Start or stop like <see cref="ToggleAsync"/>, but returns the refusal reason of a start that did not happen (no microphone,
    /// already running), so it can be shown. The default wraps <see cref="ToggleAsync"/> and reports success.
    /// </summary>
    async Task<Result<Guid>> TryToggleAsync() { await ToggleAsync(); return Result<Guid>.Success(Guid.Empty); }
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
    public event Action<TakeResult>? TakeFinished;
    public event Action<SessionResult>? SessionFinished;
    public DictationControlAdapter(DictationService service)
    {
        this.service = service;
        service.StateChanged += _ => StateChanged?.Invoke();
        service.TakeCompleted += t => TakeFinished?.Invoke(t);
        service.SessionEnded += r => SessionFinished?.Invoke(r);
    }
    public DictationState State => service.State;
    public IReadOnlyList<ModeInfo> ListModes() => service.ListModes();
    public void SelectMode(DictationMode mode) => service.SelectMode(mode);
    public async Task ToggleAsync() => await service.ToggleAsync();
    public async Task<Result<Guid>> TryToggleAsync() => await service.ToggleAsync();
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
    public DictationState State { get => state; set { if (Set(ref state, value)) { Raise(nameof(Label)); Raise(nameof(Detail)); Raise(nameof(IsVisible)); } } }
    string notice = "";
    /// <summary>A short-lived problem or result that stays visible after the state returns to Idle, so a failure is never silent.</summary>
    public string Notice { get => notice; set { if (Set(ref notice, value ?? "")) { Raise(nameof(Label)); Raise(nameof(Detail)); Raise(nameof(IsVisible)); } } }
    public bool IsVisible => state is not DictationState.Idle || notice.Length > 0;
    /// <summary>True when the notice is on screen: there is one, and the HUD is in a resting state (an active state shows its own label instead).</summary>
    public bool ShowsNotice => notice.Length > 0 && (state is DictationState.Idle or DictationState.Completed or DictationState.Failed);
    /// <summary>The reason behind a "Needs attention" headline (the notice text). Empty while an active state is shown, so the HUD never mixes the two.</summary>
    public string Detail => ShowsNotice ? notice : "";
    public string Label => ShowsNotice ? "Needs attention" : state switch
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

/// <summary>
/// The Command Center state. Thread-affine by construction: once <see cref="Attach"/> is given the host's UI marshaller, every engine event
/// (state change, take finished, session ended) is posted to it before anything is touched, and every collection and property write happens
/// there. Engine events arrive on pool threads (a take finishing, a session ending); the window reads the collections from the UI thread.
/// </summary>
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

    Func<Action, bool>? post;
    bool attached;
    int refreshStarted;   // read and written from any thread
    int refreshApplied;   // only touched inside the UI-side apply step
    int noticeSeq;        // UI side only: which notice is current
    int noticeArmed = -1; // UI side only: the notice whose clear timer is running

    /// <summary>
    /// Raised when work that nobody awaits (a take-finished handler, work run inline after the marshaller refused it) throws, so the host can
    /// log it. Subscriber exceptions are swallowed. May be raised on any thread.
    /// </summary>
    public event Action<Exception>? Faulted;

    void ReportFault(Exception e) { try { Faulted?.Invoke(e); } catch (Exception) { } }

    /// <summary>Watches a fire-and-forget task so a fault is reported through <see cref="Faulted"/> instead of vanishing unobserved.</summary>
    void Track(Task task) => task.ContinueWith(t => ReportFault(t.Exception!.GetBaseException()), CancellationToken.None,
        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    /// <summary>
    /// Runs <paramref name="work"/> on the UI side. With no marshaller attached (unit tests) it runs inline. When the marshaller refuses the
    /// item (the dispatcher queue is shutting down) or throws, the work runs inline on the calling thread instead, so nothing waiting on it hangs.
    /// </summary>
    void Dispatch(Action work)
    {
        var p = post;
        if (p is null) { work(); return; }
        bool accepted;
        try { accepted = p(work); } catch (Exception) { accepted = false; }
        if (accepted) return;
        try { work(); } catch (Exception e) { ReportFault(e); }
    }

    void Post(Action work) => Dispatch(work);

    /// <summary>Like <see cref="Post"/>, but completes once the work has run (or faulted with its exception).</summary>
    Task OnUiAsync(Action work)
    {
        if (post is null) { work(); return Task.CompletedTask; }
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatch(() => { try { work(); done.SetResult(); } catch (Exception e) { done.SetException(e); } });
        return done.Task;
    }

    /// <summary>A marshaller that posts to a captured <see cref="SynchronizationContext"/>.</summary>
    public static Action<Action> PostTo(SynchronizationContext context) => work => context.Post(_ => work(), null);

    /// <summary>Shown when the settings file cannot be read (damaged, or protected for another Windows account).</summary>
    public static string SettingsUnreadableNotice(string failureType) =>
        $"Your settings could not be read ({failureType}), so dictation may not start. Open Settings to enter them again.";

    /// <summary>
    /// Reloads modes, takes, usage and the HUD state. All reads happen first; the result is applied in one synchronous step on the UI side,
    /// in place (no transient empty list). A refresh that finishes after a newer one has already applied is dropped, so slow list calls can never roll the screen back.
    /// </summary>
    public async Task RefreshAsync()
    {
        int generation = Interlocked.Increment(ref refreshStarted);
        // Modes and usage read the settings file. An unreadable file must not abort the refresh (the tray and Quit have to keep working):
        // what could be read is applied and the problem is shown as a notice.
        IReadOnlyList<ModeInfo>? modes = null;
        string? settingsFailure = null;
        try { modes = dictation.ListModes(); } catch (Exception e) { settingsFailure = e.GetType().Name; }
        IReadOnlyList<TranscriptSummary>? list = null;
        Exception? listFailure = null;
        try { list = await takes.ListAsync(); } catch (Exception e) { listFailure = e; }
        UsageSnapshot? usage = null;
        try { usage = meter.Snapshot(settings.Current.Caps); } catch (Exception e) { settingsFailure ??= e.GetType().Name; }
        await OnUiAsync(() =>
        {
            if (generation <= refreshApplied) return;
            refreshApplied = generation;
            if (modes is not null)
            {
                CollectionSync.Sync(Modes, modes, m => m.Mode, ModeEquals);
                CurrentMode = Modes.FirstOrDefault(m => m.IsCurrent);
            }
            if (list is not null) CollectionSync.Sync(Takes, list, t => t.Id, EqualityComparer<TranscriptSummary>.Default.Equals);
            if (usage is { } snapshot) Usage.Update(snapshot);
            SetHudState(dictation.State);
            if (settingsFailure is not null) ShowNoticeNow(SettingsUnreadableNotice(settingsFailure));
        });
        if (listFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(listFailure).Throw();
    }

    /// <summary>
    /// The first refresh at launch. A failure to list the takes becomes a notice instead of an exception, so the rest of startup (tray,
    /// hotkeys, Quit) still comes up.
    /// </summary>
    public async Task RefreshForStartupAsync()
    {
        try { await RefreshAsync(); }
        catch (Exception e) { ShowNotice($"The list of takes could not be loaded ({e.GetType().Name})."); }
    }

    static bool ModeEquals(ModeInfo a, ModeInfo b) => a.Mode == b.Mode && a.Name == b.Name && a.Tier == b.Tier && a.Slot == b.Slot
        && a.UsesClipboard == b.UsesClipboard && a.IsCurrent == b.IsCurrent && a.Prefixes.AsSpan().SequenceEqual(b.Prefixes);

    /// <summary>
    /// Follows dictation state changes that no button caused (hold release, silence stop) so the HUD stays truthful. Call once from the host,
    /// on the UI thread. Pass the host's UI marshaller (for WinUI, the DispatcherQueue): without one the handlers run on whatever thread raised the event.
    /// The state is read when the posted work runs, so a late callback can only ever show the latest state.
    /// </summary>
    public void Attach(Action<Action>? marshal = null)
    {
        if (marshal is null) AttachDispatcher(null);
        else AttachDispatcher(work => { marshal(work); return true; });
    }

    /// <summary>
    /// Like <see cref="Attach"/>, for a marshaller that reports whether it accepted the item (a WinUI DispatcherQueue.TryEnqueue). A refused
    /// item is run inline, so a caller awaiting it never hangs on a dispatcher that is shutting down.
    /// </summary>
    public void AttachDispatcher(Func<Action, bool>? tryPost)
    {
        if (attached) return;
        attached = true;
        post = tryPost;
        dictation.StateChanged += () => Post(() => SetHudState(dictation.State));
        dictation.TakeFinished += take => Post(() => Track(OnTakeFinishedAsync(take)));
        dictation.SessionFinished += session => Post(() => { if (TakeNotices.Describe(session) is { } text) ShowNoticeNow(text); });
    }

    /// <summary>How long the HUD shows a notice, counted from when it is first on screen (not from when it was raised). Tests shorten it.</summary>
    public TimeSpan NoticeDuration { get; set; } = TimeSpan.FromSeconds(8);

    /// <summary>The wait behind <see cref="NoticeDuration"/>. A seam so tests can release the clear step by hand.</summary>
    public Func<TimeSpan, Task> NoticeDelay { get; set; } = Task.Delay;

    /// <summary>Shows a message on the status line and the HUD. The status line keeps it until something else replaces it. Safe from any thread.</summary>
    public void ShowNotice(string text) => Post(() => ShowNoticeNow(text));

    void ShowNoticeNow(string text)
    {
        Status = text;
        noticeSeq++;
        Hud.Notice = text;
        ArmNoticeTimer();
    }

    void SetHudState(DictationState state)
    {
        Hud.State = state;
        ArmNoticeTimer();
    }

    /// <summary>
    /// Starts the clear timer once the notice is actually displayable. A notice raised mid-session (a microphone fallback during Arming) is
    /// hidden by the active label, so its time only starts when the HUD returns to a resting state.
    /// </summary>
    void ArmNoticeTimer()
    {
        if (!Hud.ShowsNotice || noticeArmed == noticeSeq) return;
        noticeArmed = noticeSeq;
        _ = ClearNoticeLaterAsync(Hud.Notice, noticeSeq);
    }

    async Task ClearNoticeLaterAsync(string text, int seq)
    {
        try { await NoticeDelay(NoticeDuration); } catch (Exception) { return; }
        Post(() =>
        {
            if (noticeSeq != seq || Hud.Notice != text) return;       // replaced by a newer notice, which has its own timer
            if (!Hud.ShowsNotice) { noticeArmed = -1; return; }       // the HUD went active meanwhile: wait for the next resting state
            Hud.Notice = "";
        });
    }

    /// <summary>Says why a start was refused (no microphone, already running). Safe from any thread; shows nothing for a plain cancel.</summary>
    public void ReportStartFailure(ReasonCode reason)
    {
        if (TakeNotices.DescribeStartFailure(reason) is { } text) ShowNotice(text);
    }

    /// <summary>A take finished on its own (silence stop, hold release, hands-free): reload the list and say what happened.</summary>
    public async Task OnTakeFinishedAsync(TakeResult take)
    {
        try { await RefreshAsync(); } catch { /* the list is best effort; the message below still matters */ }
        await OnUiAsync(() =>
        {
            if (TakeNotices.Describe(take) is { } text) ShowNoticeNow(text);
            else Status = "Pasted";
        });
    }

    public void ReportStatus(string text) => Post(() => Status = text);
    public async Task SelectModeAsync(DictationMode mode) { dictation.SelectMode(mode); await RefreshAsync(); Status = $"Mode: {CurrentMode?.Name}"; }

    public async Task ToggleAsync()
    {
        var started = await dictation.TryToggleAsync();
        await RefreshAsync();
        if (!started.Ok && TakeNotices.DescribeStartFailure(started.Reason) is { } refusal) { ShowNoticeNow(refusal); return; } // a refused start keeps its reason
        if (Hud.Notice.Length > 0) Status = Hud.Notice; else Status = Hud.Label.Length > 0 ? Hud.Label : "Ready"; // never overwrite the reason with the generic label
    }

    public async Task CancelAsync() { await dictation.CancelAsync(); await RefreshAsync(); Status = "Cancelled"; }
    public async Task CopyTakeAsync(Guid id, bool raw = false) => Status = await takes.CopyAsync(id, raw);
    public async Task InsertTakeAsync(Guid id, bool raw = false) => Status = await takes.InsertAsync(id, raw);
}

/// <summary>
/// What the take list shows, captured once together with the id of every row, so the row the user clicks can only ever resolve to the
/// take that row displayed (the live collection may already have moved on by the time the click is handled).
/// </summary>
public sealed class TakeListSnapshot
{
    public static readonly TakeListSnapshot Empty = new([], []);
    readonly Guid[] ids;
    public IReadOnlyList<string> Rows { get; }
    TakeListSnapshot(IReadOnlyList<string> rows, Guid[] ids) { Rows = rows; this.ids = ids; }

    public static TakeListSnapshot From(IEnumerable<TranscriptSummary> takes)
    {
        var list = takes.ToList(); // one enumeration feeds both the rows and the ids
        return new(list.Select(t => $"{t.Slot}  {t.Captured.LocalDateTime:t}  {t.Mode}  {t.LastInsertion}").ToList(), list.Select(t => t.Id).ToArray());
    }

    /// <summary>The take shown at <paramref name="row"/>, or null when nothing (or an out-of-range row) is selected.</summary>
    public Guid? IdAt(int row) => row >= 0 && row < ids.Length ? ids[row] : null;
    public int IndexOf(Guid id) => Array.IndexOf(ids, id);
}

/// <summary>In-place synchronization of an observable collection: few events, never a transient empty list.</summary>
public static class CollectionSync
{
    public static void Sync<T, TKey>(ObservableCollection<T> target, IReadOnlyList<T> source, Func<T, TKey> key, Func<T, T, bool> equal) where TKey : notnull
    {
        var wanted = new HashSet<TKey>(source.Select(key));
        for (int i = target.Count - 1; i >= 0; i--) if (!wanted.Contains(key(target[i]))) target.RemoveAt(i); // rows that left first, so the rest need no shuffling
        for (int i = 0; i < source.Count; i++)
        {
            var item = source[i];
            if (i >= target.Count) { target.Add(item); continue; }
            var k = key(item);
            if (EqualityComparer<TKey>.Default.Equals(key(target[i]), k)) { if (!equal(target[i], item)) target[i] = item; continue; }
            int found = -1;
            for (int j = i + 1; j < target.Count && found < 0; j++) if (EqualityComparer<TKey>.Default.Equals(key(target[j]), k)) found = j;
            if (found < 0) target.Insert(i, item);
            else { target.Move(found, i); if (!equal(target[i], item)) target[i] = item; }
        }
        while (target.Count > source.Count) target.RemoveAt(target.Count - 1);
    }
}

/// <summary>Where the passive HUD goes on first show: inside the primary display's work area, whatever the OS default placement was.</summary>
public static class HudPlacement
{
    /// <summary>Top-centre of the work area (<paramref name="topMargin"/> below its top edge), clamped so the whole window stays inside it.</summary>
    public static (int X, int Y) Compute(int areaX, int areaY, int areaWidth, int areaHeight, int width, int height, int topMargin = 24)
    {
        int x = areaX + (areaWidth - width) / 2;
        int y = areaY + topMargin;
        x = Math.Max(areaX, Math.Min(x, areaX + Math.Max(0, areaWidth - width)));
        y = Math.Max(areaY, Math.Min(y, areaY + Math.Max(0, areaHeight - height)));
        return (x, y);
    }
}

/// <summary>Which sound a state change plays. Decided from the change itself (from and to), so near-simultaneous changes cannot confuse each other.</summary>
public enum Cue { None, Start, Stop }

public static class CueRules
{
    public static Cue For(DictationState from, DictationState to)
    {
        static bool Recording(DictationState s) => s is DictationState.Listening or DictationState.Segmenting;
        if (from == DictationState.Idle && to is DictationState.Arming or DictationState.Listening) return Cue.Start;
        if (Recording(from) && !Recording(to)) return Cue.Stop;
        return Cue.None;
    }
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
            case "toggle":
            {
                var r = await dictation.TryToggleAsync();
                return !r.Ok && TakeNotices.DescribeStartFailure(r.Reason) is { } refusal ? refusal : "Toggled dictation";
            }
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
