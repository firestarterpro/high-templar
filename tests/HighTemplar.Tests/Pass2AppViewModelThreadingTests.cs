using System.Collections.Concurrent;
using HighTemplar.Application;
using HighTemplar.Engine;
using HighTemplar.ViewModels;
using Xunit;

namespace HighTemplar.Tests;

/// <summary>A single "UI" thread with a work queue, the shape of a WinUI dispatcher. Anything posted runs on that one thread.</summary>
sealed class Pass2AppPump : IDisposable
{
    readonly BlockingCollection<Action> queue = [];
    readonly Thread thread;
    public int ThreadId { get; private set; }
    public ConcurrentQueue<Exception> Errors { get; } = [];

    public Pass2AppPump()
    {
        using var ready = new ManualResetEventSlim();
        thread = new Thread(() =>
        {
            ThreadId = Environment.CurrentManagedThreadId;
            ready.Set();
            foreach (var work in queue.GetConsumingEnumerable())
            {
                try { work(); } catch (Exception e) { Errors.Enqueue(e); }
            }
        }) { IsBackground = true, Name = "pass2-app-pump" };
        thread.Start();
        ready.Wait();
    }

    public void Post(Action work) => queue.Add(work);

    public Task Flush()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() => done.SetResult());
        return done.Task;
    }

    public void Dispose() { queue.CompleteAdding(); thread.Join(2000); }
}

sealed class Pass2AppDictation : IDictationControl
{
    public DictationState State { get; set; } = DictationState.Idle;
    public event Action? StateChanged;
    public event Action<TakeResult>? TakeFinished;
    public event Action<SessionResult>? SessionFinished;
    public Result<Guid> ToggleResult { get; set; } = Result<Guid>.Success(Guid.Empty);
    public bool ResultAware { get; set; }
    public int Toggles;
    public void RaiseState() => StateChanged?.Invoke();
    public void Finish(TakeResult t) => TakeFinished?.Invoke(t);
    public void End(SessionResult s) => SessionFinished?.Invoke(s);
    public IReadOnlyList<ModeInfo> ListModes() => [new(DictationMode.Raw, "Raw", ModeTier.Core, 1, [], false, false), new(DictationMode.Clean, "Clean", ModeTier.Core, 2, [], false, true)];
    public void SelectMode(DictationMode m) { }
    public Task ToggleAsync() { Toggles++; return Task.CompletedTask; }
    public async Task<Result<Guid>> TryToggleAsync() { await ToggleAsync(); return ToggleResult; }
    public Task CancelAsync() => Task.CompletedTask;
}

sealed class Pass2AppTakes(Func<int, Task<IReadOnlyList<TranscriptSummary>>> list) : ITakeActions
{
    int calls, completed;
    public int Calls => Volatile.Read(ref calls);
    public int Completed => Volatile.Read(ref completed);
    public async Task<IReadOnlyList<TranscriptSummary>> ListAsync()
    {
        int n = Interlocked.Increment(ref calls);
        try { return await list(n); } finally { Interlocked.Increment(ref completed); }
    }
    public Task<string> CopyAsync(Guid id, bool raw) => Task.FromResult("");
    public Task<string> InsertAsync(Guid id, bool raw) => Task.FromResult("");

    public static IReadOnlyList<TranscriptSummary> Rows(int count, int slot = 1, int first = 0) =>
        Enumerable.Range(first, count).Select(i => new TranscriptSummary(new Guid(i + 1, 0, 0, new byte[8]), new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero),
            DictationMode.Clean, TransformOutcome.Succeeded, InsertionOutcome.Confirmed, slot)).ToList();
}

sealed class Pass2AppMeter : IUsageMeter
{
    public void RecordSpeech(int r, double a, bool l) { }
    public void RecordText(int r, long i, long o, bool l) { }
    public UsageSnapshot Snapshot(UsageCaps caps) => new(default, 0, 0, 0, 0, 0, 0, 0, 0, false, false);
}

sealed class Pass2AppSettings : ISettingsSource { public DictationSettings Current { get; } = new(); }

public class Pass2AppViewModelThreadingTests
{
    static TakeResult Take(TakeOutcome o = TakeOutcome.Inserted, ReasonCode r = ReasonCode.None) =>
        new(Guid.NewGuid(), Guid.NewGuid(), o, r, null, InsertionOutcome.NotAttempted, InsertionStrategy.None, 0, 0);

    static async Task Until(Func<bool> condition, int seconds = 10)
    {
        var limit = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition() && DateTime.UtcNow < limit) await Task.Delay(5);
        Assert.True(condition(), "condition not reached in time");
    }

    [Fact]
    public async Task Engine_events_raised_on_pool_threads_touch_the_view_model_only_on_the_ui_thread()
    {
        using var pump = new Pass2AppPump();
        var d = new Pass2AppDictation();
        var takes = new Pass2AppTakes(async _ => { await Task.Yield(); return Pass2AppTakes.Rows(5); });
        var vm = new CommandCenterViewModel(d, takes, new Pass2AppMeter(), new Pass2AppSettings());
        var threads = new ConcurrentBag<int>();
        void Note() => threads.Add(Environment.CurrentManagedThreadId);
        vm.Takes.CollectionChanged += (_, _) => Note();
        vm.Modes.CollectionChanged += (_, _) => Note();
        vm.PropertyChanged += (_, _) => Note();
        vm.Hud.PropertyChanged += (_, _) => Note();
        vm.Usage.PropertyChanged += (_, _) => Note();
        vm.Attach(pump.Post);

        await Task.Run(() => { d.State = DictationState.Listening; d.RaiseState(); });
        await Task.Run(() => d.Finish(Take(TakeOutcome.Failed, ReasonCode.ProviderAuth)));
        await Until(() => vm.Takes.Count == 5 && vm.Status.Contains("rejected the key"));
        await Task.Run(() => d.End(new SessionResult(Guid.NewGuid(), RecordingStyle.Tap, ReasonCode.NoSpeechDetected, [])));
        await Until(() => vm.Status.Contains("No speech"));
        await pump.Flush();

        Assert.NotEmpty(threads);
        Assert.All(threads, id => Assert.Equal(pump.ThreadId, id));
        Assert.Empty(pump.Errors);
    }

    [Fact]
    public async Task Two_hundred_concurrent_take_events_never_race_a_reader_on_the_ui_thread_and_leave_no_duplicates()
    {
        using var pump = new Pass2AppPump();
        var d = new Pass2AppDictation();
        var takes = new Pass2AppTakes(async n => { await Task.Yield(); if (n % 3 == 0) await Task.Delay(1); return Pass2AppTakes.Rows(50); });
        var vm = new CommandCenterViewModel(d, takes, new Pass2AppMeter(), new Pass2AppSettings());
        vm.Attach(pump.Post);
        var readerErrors = new ConcurrentQueue<Exception>();
        int reads = 0; bool stop = false;
        void Read()
        {
            // What MainWindow.Mirror does, on the UI thread: enumerate and copy both collections.
            try { _ = vm.Takes.Select(t => t.Id).ToList(); _ = vm.Modes.ToList(); Interlocked.Increment(ref reads); }
            catch (Exception e) { readerErrors.Enqueue(e); }
            if (!Volatile.Read(ref stop)) pump.Post(Read);
        }
        pump.Post(Read);

        Parallel.For(0, 200, new ParallelOptions { MaxDegreeOfParallelism = 16 }, _ => d.Finish(Take()));
        await Until(() => takes.Completed == 200);
        await Until(() => vm.Takes.Count == 50 && vm.Status == "Pasted");
        for (int i = 0; i < 10; i++) await pump.Flush();
        Volatile.Write(ref stop, true);
        await pump.Flush();

        Assert.Empty(readerErrors);
        Assert.Empty(pump.Errors);
        Assert.True(reads > 0);
        Assert.Equal(50, vm.Takes.Count);
        Assert.Equal(50, vm.Takes.Select(t => t.Id).Distinct().Count());
        Assert.Equal(2, vm.Modes.Count);
    }

    [Fact]
    public async Task A_slow_older_refresh_that_finishes_last_cannot_roll_the_list_back()
    {
        var gate = new TaskCompletionSource();
        var takes = new Pass2AppTakes(async n =>
        {
            if (n == 1) { await gate.Task; return Pass2AppTakes.Rows(3, slot: 1); } // started first, answers last, with old data
            return Pass2AppTakes.Rows(3, slot: 2);
        });
        var vm = new CommandCenterViewModel(new Pass2AppDictation(), takes, new Pass2AppMeter(), new Pass2AppSettings());
        var first = vm.RefreshAsync();
        await vm.RefreshAsync();
        Assert.All(vm.Takes, t => Assert.Equal(2, t.Slot));
        gate.SetResult();
        await first;
        Assert.All(vm.Takes, t => Assert.Equal(2, t.Slot));
    }

    [Fact]
    public async Task Ten_overlapping_take_events_with_varying_latency_end_on_the_data_of_the_last_started_refresh()
    {
        using var pump = new Pass2AppPump();
        var d = new Pass2AppDictation();
        var takes = new Pass2AppTakes(async n => { await Task.Delay((11 - n) * 15); return Pass2AppTakes.Rows(4, slot: n); }); // later calls answer sooner
        var vm = new CommandCenterViewModel(d, takes, new Pass2AppMeter(), new Pass2AppSettings());
        vm.Attach(pump.Post);
        for (int i = 0; i < 10; i++) { d.Finish(Take()); await pump.Flush(); await Task.Delay(1); }
        await Until(() => takes.Completed == 10);
        await Until(() => vm.Status == "Pasted");
        for (int i = 0; i < 5; i++) await pump.Flush();
        Assert.Equal(4, vm.Takes.Count);
        Assert.Equal(4, vm.Takes.Select(t => t.Id).Distinct().Count());
        Assert.All(vm.Takes, t => Assert.Equal(10, t.Slot)); // the newest-started refresh won, not the last to answer
    }

    [Fact]
    public async Task A_refresh_that_changes_one_row_does_not_empty_the_list_or_flood_the_view_with_events()
    {
        int call = 0;
        var takes = new Pass2AppTakes(_ => Task.FromResult(++call == 1 ? Pass2AppTakes.Rows(50, first: 0) : Pass2AppTakes.Rows(50, first: 1))); // the oldest row falls off the top, one new row arrives at the end
        var vm = new CommandCenterViewModel(new Pass2AppDictation(), takes, new Pass2AppMeter(), new Pass2AppSettings());
        await vm.RefreshAsync();
        int events = 0, emptyViews = 0;
        vm.Takes.CollectionChanged += (_, _) => { events++; if (vm.Takes.Count == 0) emptyViews++; };
        await vm.RefreshAsync();
        Assert.InRange(events, 1, 2);
        Assert.Equal(0, emptyViews);
        Assert.Equal(50, vm.Takes.Count);
        Assert.Equal(new Guid(51, 0, 0, new byte[8]), vm.Takes[^1].Id);

        events = 0;
        call = 1; // the next call returns the same rows 1..50 that are already shown
        await vm.RefreshAsync();
        Assert.Equal(0, events);
    }

    [Fact]
    public async Task A_late_state_callback_always_shows_the_latest_state_whatever_order_the_posted_work_runs_in()
    {
        var d = new Pass2AppDictation();
        var queue = new List<Action>();
        var vm = new CommandCenterViewModel(d, new Pass2AppTakes(_ => Task.FromResult(Pass2AppTakes.Rows(0))), new Pass2AppMeter(), new Pass2AppSettings());
        vm.Attach(queue.Add);
        d.State = DictationState.Listening; d.RaiseState();
        d.State = DictationState.Idle; d.RaiseState();
        Assert.Equal(2, queue.Count);
        queue.Reverse(); // the posted callbacks arrive out of order
        foreach (var work in queue) work();
        Assert.Equal(DictationState.Idle, vm.Hud.State);
        Assert.False(vm.Hud.IsVisible);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Notices_raised_from_any_thread_are_applied_on_the_ui_thread_and_clear_there()
    {
        using var pump = new Pass2AppPump();
        var vm = new CommandCenterViewModel(new Pass2AppDictation(), new Pass2AppTakes(_ => Task.FromResult(Pass2AppTakes.Rows(0))), new Pass2AppMeter(), new Pass2AppSettings());
        // The clear step is released by hand, so the test never races a short wall-clock window: the notice is on screen until the test says so.
        var release = new TaskCompletionSource();
        vm.NoticeDelay = _ => release.Task;
        var threads = new ConcurrentBag<int>();
        var seenNotices = new ConcurrentQueue<string>(); // every value the notice took, recorded as it changed
        vm.Hud.PropertyChanged += (_, e) =>
        {
            threads.Add(Environment.CurrentManagedThreadId);
            if (e.PropertyName == nameof(HudViewModel.Detail)) seenNotices.Enqueue(vm.Hud.Notice);
        };
        vm.Attach(pump.Post);
        await Task.Run(() => vm.ReportStartFailure(ReasonCode.AudioDeviceUnavailable));
        await Until(() => vm.Hud.Notice.Length > 0);
        release.SetResult();
        await Until(() => vm.Hud.Notice.Length == 0);
        await pump.Flush();
        Assert.Contains(seenNotices, n => n.Length > 0); // it was set, and then cleared
        Assert.Equal("", seenNotices.Last());
        Assert.NotEmpty(threads);
        Assert.All(threads, id => Assert.Equal(pump.ThreadId, id));
    }

    [Fact]
    public void The_take_list_snapshot_resolves_a_row_to_the_take_it_displayed_even_after_the_live_list_moved_on()
    {
        var live = Pass2AppTakes.Rows(3).ToList();
        var shown = TakeListSnapshot.From(live);
        var firstShown = live[0].Id;
        live.Insert(0, Pass2AppTakes.Rows(1, first: 99)[0]); // a new take arrives before Mirror runs again
        Assert.Equal(firstShown, shown.IdAt(0));             // the row the user clicked still means the take it displayed
        Assert.NotEqual(firstShown, live[0].Id);
        Assert.Null(shown.IdAt(-1));
        Assert.Null(shown.IdAt(3));
        Assert.Equal(1, shown.IndexOf(live[2].Id));
        Assert.Equal(3, shown.Rows.Count);
    }

    [Theory]
    [InlineData(DictationState.Idle, DictationState.Arming, Cue.Start)]
    [InlineData(DictationState.Idle, DictationState.Listening, Cue.Start)]
    [InlineData(DictationState.Arming, DictationState.Listening, Cue.None)]
    [InlineData(DictationState.Listening, DictationState.Segmenting, Cue.None)]
    [InlineData(DictationState.Listening, DictationState.Idle, Cue.Stop)]
    [InlineData(DictationState.Segmenting, DictationState.Transcribing, Cue.Stop)]
    [InlineData(DictationState.Completed, DictationState.Idle, Cue.None)]
    [InlineData(DictationState.Failed, DictationState.Idle, Cue.None)]
    public void The_cue_is_decided_from_the_change_itself(DictationState from, DictationState to, Cue expected) =>
        Assert.Equal(expected, CueRules.For(from, to));

    [Theory]
    [InlineData(0, 0, 1920, 1040, 260, 48)]
    [InlineData(-1920, 0, 1920, 1040, 260, 120)]  // a work area left of the origin
    [InlineData(0, 40, 200, 100, 260, 120)]       // window larger than the area: pinned to its corner, never outside the origin
    [InlineData(100, 100, 300, 300, 260, 120)]
    public void The_hud_is_placed_inside_the_work_area(int ax, int ay, int aw, int ah, int w, int h)
    {
        var (x, y) = HudPlacement.Compute(ax, ay, aw, ah, w, h);
        Assert.True(x >= ax && y >= ay);
        if (w <= aw) Assert.True(x + w <= ax + aw);
        if (h <= ah) Assert.True(y + h <= ay + ah);
    }

    [Fact]
    public void Syncing_a_prepended_row_is_one_insert_and_one_removal_and_keeps_the_collection_equal_to_the_source()
    {
        var target = new System.Collections.ObjectModel.ObservableCollection<TranscriptSummary>(Pass2AppTakes.Rows(50, first: 0));
        var source = Pass2AppTakes.Rows(1, first: 99).Concat(Pass2AppTakes.Rows(49, first: 0)).ToList();
        int events = 0;
        target.CollectionChanged += (_, _) => events++;
        CollectionSync.Sync(target, source, t => t.Id, EqualityComparer<TranscriptSummary>.Default.Equals);
        Assert.Equal(2, events);
        Assert.Equal(source.Select(t => t.Id), target.Select(t => t.Id));
    }

    [Fact]
    public void Syncing_a_shuffled_source_with_duplicates_still_ends_equal_to_the_source()
    {
        var rows = Pass2AppTakes.Rows(6);
        var target = new System.Collections.ObjectModel.ObservableCollection<TranscriptSummary>(rows);
        var source = new List<TranscriptSummary> { rows[3], rows[0], rows[3], rows[5] };
        CollectionSync.Sync(target, source, t => t.Id, EqualityComparer<TranscriptSummary>.Default.Equals);
        Assert.Equal(source.Select(t => t.Id), target.Select(t => t.Id));
    }
}
