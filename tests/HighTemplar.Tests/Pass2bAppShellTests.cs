using System.Collections.Concurrent;
using HighTemplar.Application;
using HighTemplar.Application.Providers;
using HighTemplar.Engine;
using HighTemplar.Persistence;
using HighTemplar.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Xunit;

namespace HighTemplar.Tests;

/// <summary>Pass 2b repairs to the app shell: tray outcome, startup fault policy, tolerant refresh, notice timing, dispatcher refusal.</summary>
public class Pass2bAppShellViewModelTests
{
    static readonly TimeSpan Guard = TimeSpan.FromSeconds(30); // a hang guard that fails the test, never a timing assertion

    sealed class ManualDelay
    {
        readonly List<TaskCompletionSource> pending = [];
        public int Count { get { lock (pending) return pending.Count; } }
        public Task Wait(TimeSpan _)
        {
            var tcs = new TaskCompletionSource(); // continuations run inside Release, so the effect is visible when Release returns
            lock (pending) pending.Add(tcs);
            return tcs.Task;
        }
        public void Release(int index) { TaskCompletionSource t; lock (pending) t = pending[index]; t.SetResult(); }
    }

    sealed class UnreadableSettings : ISettingsSource
    {
        public DictationSettings Current => throw new InvalidOperationException("secret-path-in-message");
    }

    sealed class UnreadableModesDictation : IDictationControl
    {
        public DictationState State => DictationState.Idle;
        public IReadOnlyList<ModeInfo> ListModes() => throw new InvalidOperationException("secret-path-in-message");
        public void SelectMode(DictationMode mode) { }
        public Task ToggleAsync() => Task.CompletedTask;
        public Task CancelAsync() => Task.CompletedTask;
    }

    static CommandCenterViewModel Make(Pass2AppDictation d, ManualDelay? delay = null, Func<int, Task<IReadOnlyList<TranscriptSummary>>>? list = null)
    {
        var vm = new CommandCenterViewModel(d, new Pass2AppTakes(list ?? (_ => Task.FromResult(Pass2AppTakes.Rows(0)))), new Pass2AppMeter(), new Pass2AppSettings());
        if (delay is not null) vm.NoticeDelay = delay.Wait;
        return vm;
    }

    // ---- finding 12: the tray decision ----

    [Fact]
    public void A_missing_tray_turns_close_to_tray_off_says_so_and_makes_the_close_button_quit()
    {
        var tray = new TrayViewModel(new Pass2AppDictation());
        Assert.True(tray.ShouldHideOnClose(false));
        Assert.False(tray.ShouldQuitOnClose(false));

        var notice = tray.ApplyTrayOutcome(trayCreated: false);

        Assert.False(string.IsNullOrWhiteSpace(notice));
        Assert.False(tray.CloseToTray);
        Assert.False(tray.TrayAvailable);
        Assert.False(tray.ShouldHideOnClose(false));
        Assert.True(tray.ShouldQuitOnClose(false));
        Assert.False(tray.ShouldQuitOnClose(true)); // already quitting: no second quit
    }

    [Fact]
    public void A_created_tray_keeps_close_to_tray_and_gives_no_notice()
    {
        var tray = new TrayViewModel(new Pass2AppDictation());
        Assert.Null(tray.ApplyTrayOutcome(trayCreated: true));
        Assert.True(tray.CloseToTray);
        Assert.True(tray.TrayAvailable);
        Assert.True(tray.ShouldHideOnClose(false));
        Assert.False(tray.ShouldQuitOnClose(false));
    }

    // ---- finding 28: startup fault policy and tolerant refresh ----

    [Fact]
    public void A_ui_exception_is_not_marked_handled_until_startup_has_finished()
    {
        var policy = new UiFaultPolicy();
        Assert.False(policy.ShouldMarkHandled);
        policy.MarkStartupFinished();
        Assert.True(policy.ShouldMarkHandled);
        Assert.True(policy.StartupFinished);
    }

    [Fact]
    public async Task An_unreadable_settings_file_does_not_fail_the_refresh_and_is_shown_as_a_notice_without_its_message()
    {
        var vm = new CommandCenterViewModel(new Pass2AppDictation(), new Pass2AppTakes(_ => Task.FromResult(Pass2AppTakes.Rows(3))), new Pass2AppMeter(), new UnreadableSettings());
        await vm.RefreshAsync().WaitAsync(Guard);
        Assert.Equal(3, vm.Takes.Count);   // what could be read is still applied
        Assert.Equal(2, vm.Modes.Count);
        Assert.Contains("settings could not be read", vm.Status);
        Assert.Contains("InvalidOperationException", vm.Hud.Notice);
        Assert.DoesNotContain("secret-path-in-message", vm.Status);
        Assert.DoesNotContain("secret-path-in-message", vm.Hud.Notice);
    }

    [Fact]
    public async Task Modes_that_cannot_be_read_do_not_fail_the_refresh_either()
    {
        var vm = new CommandCenterViewModel(new UnreadableModesDictation(), new Pass2AppTakes(_ => Task.FromResult(Pass2AppTakes.Rows(2))), new Pass2AppMeter(), new Pass2AppSettings());
        await vm.RefreshAsync().WaitAsync(Guard);
        Assert.Equal(2, vm.Takes.Count);
        Assert.Empty(vm.Modes);
        Assert.Contains("settings could not be read", vm.Hud.Notice);
    }

    [Fact]
    public async Task The_startup_refresh_turns_a_take_list_failure_into_a_notice_instead_of_throwing()
    {
        var vm = Make(new Pass2AppDictation(), list: _ => throw new IOException("secret-path-in-message"));
        await vm.RefreshForStartupAsync().WaitAsync(Guard);
        Assert.Contains("IOException", vm.Hud.Notice);
        Assert.DoesNotContain("secret-path-in-message", vm.Hud.Notice);
    }

    [Fact]
    public async Task The_normal_refresh_still_reports_a_take_list_failure_to_its_caller()
    {
        var vm = Make(new Pass2AppDictation(), list: _ => throw new IOException("x"));
        await Assert.ThrowsAsync<IOException>(() => vm.RefreshAsync());
    }

    // ---- finding 32: the notice stays on screen for its full time ----

    [Fact]
    public void A_notice_raised_while_the_hud_is_listening_starts_its_clock_only_when_the_hud_rests()
    {
        var d = new Pass2AppDictation { State = DictationState.Listening };
        var delay = new ManualDelay();
        var vm = Make(d, delay);
        vm.Attach();
        d.RaiseState();

        vm.ShowNotice("Using the default microphone.");
        Assert.Equal(0, delay.Count);                       // hidden by the active label: no clock yet
        Assert.Equal("", vm.Hud.Detail);
        Assert.Equal("Listening", vm.Hud.Label);

        d.State = DictationState.Idle; d.RaiseState();
        Assert.Equal(1, delay.Count);                       // the clock starts when it can be seen
        Assert.Equal("Using the default microphone.", vm.Hud.Detail);
        Assert.Equal("Needs attention", vm.Hud.Label);

        delay.Release(0);
        Assert.Equal("", vm.Hud.Notice);
        Assert.False(vm.Hud.IsVisible);
    }

    [Fact]
    public void A_clock_that_runs_out_while_the_hud_is_active_does_not_clear_the_notice_and_restarts_at_the_next_rest()
    {
        var d = new Pass2AppDictation();
        var delay = new ManualDelay();
        var vm = Make(d, delay);
        vm.Attach();

        vm.ShowNotice("Needs attention text");
        Assert.Equal(1, delay.Count);
        d.State = DictationState.Listening; d.RaiseState();
        delay.Release(0);                                   // the first clock ends while the notice is hidden
        Assert.Equal("Needs attention text", vm.Hud.Notice);

        d.State = DictationState.Idle; d.RaiseState();
        Assert.Equal(2, delay.Count);                       // a full new period at the next rest
        delay.Release(1);
        Assert.Equal("", vm.Hud.Notice);
    }

    [Fact]
    public void An_older_clock_cannot_clear_a_newer_notice_with_the_same_text()
    {
        var delay = new ManualDelay();
        var vm = Make(new Pass2AppDictation(), delay);
        vm.Attach();
        vm.ShowNotice("same");
        vm.ShowNotice("same");
        Assert.Equal(2, delay.Count);
        delay.Release(0);
        Assert.Equal("same", vm.Hud.Notice);
        delay.Release(1);
        Assert.Equal("", vm.Hud.Notice);
    }

    [Fact]
    public void A_completed_hud_without_a_notice_says_done_not_needs_attention()
    {
        var hud = new HudViewModel { State = DictationState.Completed };
        Assert.Equal("Done", hud.Label);
        Assert.Equal("", hud.Detail);
        hud.Notice = "held for review";
        Assert.Equal("Needs attention", hud.Label);
        Assert.Equal("held for review", hud.Detail);
    }

    // ---- finding 33: a refused dispatch never hangs a waiter; background faults are observed ----

    [Fact]
    public async Task A_dispatcher_that_refuses_every_item_runs_the_work_inline_and_nothing_hangs()
    {
        var d = new Pass2AppDictation();
        var vm = Make(d, list: _ => Task.FromResult(Pass2AppTakes.Rows(4)));
        int refused = 0;
        vm.AttachDispatcher(_ => { Interlocked.Increment(ref refused); return false; });

        await vm.RefreshAsync().WaitAsync(Guard);
        await vm.ToggleAsync().WaitAsync(Guard);

        Assert.True(refused >= 2);
        Assert.Equal(4, vm.Takes.Count);
        Assert.Equal(1, d.Toggles);
    }

    [Fact]
    public async Task A_dispatcher_that_throws_is_treated_as_refusing()
    {
        var vm = Make(new Pass2AppDictation(), list: _ => Task.FromResult(Pass2AppTakes.Rows(1)));
        vm.AttachDispatcher(_ => throw new InvalidOperationException("queue gone"));
        await vm.RefreshAsync().WaitAsync(Guard);
        Assert.Single(vm.Takes);
    }

    [Fact]
    public async Task A_subscriber_that_throws_while_a_take_finishes_is_reported_not_lost()
    {
        var d = new Pass2AppDictation();
        var vm = Make(d);
        var faults = new ConcurrentQueue<Exception>();
        var seen = new TaskCompletionSource();
        vm.Faulted += e => { faults.Enqueue(e); seen.TrySetResult(); };
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.Status)) throw new InvalidOperationException("view bug"); };
        vm.Attach(work => work());

        d.Finish(new TakeResult(Guid.NewGuid(), Guid.NewGuid(), TakeOutcome.Failed, ReasonCode.ProviderAuth, null, InsertionOutcome.NotAttempted, InsertionStrategy.None, 0, 0));

        await seen.Task.WaitAsync(Guard);
        Assert.IsType<InvalidOperationException>(Assert.Single(faults));
    }

    [Fact]
    public async Task A_throwing_subscriber_during_an_inline_run_after_a_refused_dispatch_is_reported()
    {
        var vm = Make(new Pass2AppDictation());
        var faults = new ConcurrentQueue<Exception>();
        vm.Faulted += faults.Enqueue;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.Status)) throw new InvalidOperationException("view bug"); };
        vm.AttachDispatcher(_ => false);          // refused, so run inline and observed
        vm.ShowNotice("hello");
        Assert.Single(faults);
        await Task.CompletedTask;
    }
}

public class Pass2bAppShutdownTests
{
    static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);
    static readonly ShutdownBudget Short = new(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100)) { Settle = TimeSpan.FromMilliseconds(100) };
    static readonly ShutdownBudget Roomy = new(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(20)) { Settle = TimeSpan.FromSeconds(20) };

    sealed class Session(List<string> log, bool active = true) : IShutdownSession
    {
        public bool IsActive { get; set; } = active;
        public Task StopAsync() { lock (log) log.Add("stop"); return Task.CompletedTask; }
        public Task CancelAsync() { lock (log) log.Add("cancel"); return Task.CompletedTask; }
    }

    sealed class BlockingDisposable(List<string> log, ManualResetEventSlim release) : IDisposable
    {
        public void Dispose() { lock (log) log.Add("blocking dispose started"); release.Wait(); }
    }

    sealed class Plain(List<string> log, string name) : IDisposable
    {
        public void Dispose() { lock (log) log.Add("dispose " + name); }
    }

    sealed class NoWriter : ISettingsWriter { public void SetMode(DictationMode mode) { } }

    // ---- finding 14: queued input work settles first ----

    [Fact]
    public async Task Queued_input_work_settles_before_the_session_is_judged_and_stopped()
    {
        var log = new List<string>();
        var release = new TaskCompletionSource();
        var session = new Session(log, active: false);
        var run = AppShutdown.RunAsync(session, Roomy, [new Plain(log, "services")], null, settle: async () =>
        {
            lock (log) log.Add("settle begins");
            await release.Task;
            session.IsActive = true;   // a start that was still opening has now produced a live session
            lock (log) log.Add("settle ends");
        });
        Assert.False(run.IsCompleted);
        release.SetResult();
        await run.WaitAsync(Guard);
        Assert.Equal(["settle begins", "settle ends", "stop", "dispose services"], log);
    }

    [Fact]
    public async Task A_settle_step_that_never_finishes_is_bounded_and_shutdown_goes_on()
    {
        var log = new List<string>(); var problems = new List<string>();
        await AppShutdown.RunAsync(new Session(log), Short, [new Plain(log, "services")], problems.Add, settle: () => new TaskCompletionSource().Task).WaitAsync(Guard);
        Assert.Equal(["stop", "dispose services"], log);
        Assert.Contains(problems, p => p.StartsWith("settle") && p.Contains("timed out"));
    }

    // ---- finding 30: the real session-active signal ----

    [Fact]
    public async Task The_shutdown_session_follows_the_coordinator_session_not_the_state_machine()
    {
        var rig = new Rig(Audio.Startup().Concat(Audio.Voiced(2)), r => r.Settings.Current = r.Settings.Current with { SilenceStop = false });
        var service = new DictationService(rig.Coordinator, rig.Settings, new NoWriter());
        var adapter = new DictationShutdownSession(service);
        Assert.False(adapter.IsActive);

        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.Tap)).Ok);
        Assert.Equal(DictationState.Listening, rig.Coordinator.Machine.State);
        Assert.True(adapter.IsActive);

        // The state machine can read Failed (or Idle after a cancel) while the session is still live and draining.
        rig.Coordinator.Machine.Transition(DictationState.Failed);
        Assert.False(rig.Coordinator.Machine.IsActive);
        Assert.True(service.IsActive);
        Assert.True(adapter.IsActive);

        await service.CancelAsync().WaitAsync(Guard);
    }

    // ---- finding 31: a blocking synchronous Dispose is bounded too ----

    [Fact]
    public async Task A_dispose_that_blocks_on_its_own_thread_cannot_hold_up_the_later_disposals()
    {
        var log = new List<string>(); var problems = new List<string>();
        using var release = new ManualResetEventSlim(false);
        try
        {
            await AppShutdown.RunAsync(null, Short, [new BlockingDisposable(log, release), new Plain(log, "next")], problems.Add).WaitAsync(Guard);
            Assert.Contains("dispose next", log);
            Assert.Contains(problems, p => p.StartsWith("BlockingDisposable") && p.Contains("timed out"));
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task A_plain_dispose_runs_once_and_reports_no_problem()
    {
        var log = new List<string>(); var problems = new List<string>();
        var plain = new Plain(log, "ok");
        await AppShutdown.RunAsync(null, Roomy, [plain], problems.Add).WaitAsync(Guard);
        Assert.Equal(["dispose ok"], log);
        Assert.Empty(problems);
    }
}

public class Pass2bAppTraceLogTests
{
    [Fact]
    public void A_backup_that_cannot_be_replaced_never_stops_logging()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "trace.log");
        var log = new RollingTraceLog(path, maxBytes: 500, rotate: (_, _) => throw new IOException("backup is locked"));
        for (int i = 0; i < 20; i++) log.Write($"line {i:D3} 0123456789012345678901234567890"); // about 840 bytes: past the cap, under twice the cap

        Assert.Contains("line 019", File.ReadAllText(path));                // the newest line is in the live file
        Assert.Contains("line 000", File.ReadAllText(path));                // and nothing was dropped
        Assert.Equal(0, log.WriteFailures);
        Assert.True(log.RotationFailures > 0);
    }

    [Fact]
    public void A_locked_backup_does_not_let_the_live_file_grow_without_limit()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "trace.log");
        var log = new RollingTraceLog(path, maxBytes: 500, rotate: (_, _) => throw new IOException("backup is locked"));
        for (int i = 0; i < 400; i++) log.Write($"line {i:D3} 0123456789012345678901234567890");

        Assert.True(new FileInfo(path).Length <= 2 * 500 + 100);
        Assert.Contains("line 399", File.ReadAllText(path));
        Assert.Equal(0, log.WriteFailures);
    }

    [Fact]
    public void A_working_rotation_still_makes_the_single_backup()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "trace.log");
        var log = new RollingTraceLog(path, maxBytes: 500);
        for (int i = 0; i < 100; i++) log.Write($"line {i:D3} 0123456789012345678901234567890");
        Assert.True(File.Exists(log.BackupPath));
        Assert.Equal(0, log.RotationFailures);
    }
}

public class Pass2bAppCompositionTests
{
    sealed class CapturingFilter(Dictionary<string, HttpMessageHandler> seen) : IHttpMessageHandlerBuilderFilter
    {
        public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) => builder =>
        {
            next(builder);
            if (builder.Name is { } name) seen[name] = builder.PrimaryHandler;
        };
    }

    [Fact]
    public void The_provider_clients_do_not_keep_cookies_for_the_life_of_the_process()
    {
        using var dir = new TempDir();
        var rig = new Rig(Rig.OneUtterance());
        var seen = new Dictionary<string, HttpMessageHandler>();
        var services = new ServiceCollection();
        services.AddSingleton<IAudioSource>(rig.Mic);
        services.AddSingleton<ITargetService>(rig.Targets);
        services.AddSingleton<IInsertionService>(rig.Insertion);
        services.AddHighTemplarPersistence(dir.Path, new XorProtector());
        services.AddHighTemplarApplication(Path.Combine(dir.Path, "Offline"));
        services.AddSingleton<IHttpMessageHandlerBuilderFilter>(new CapturingFilter(seen));
        using var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        _ = sp.GetRequiredService<GroqTranscriptionProvider>();
        _ = sp.GetRequiredService<GroqTransformProvider>();

        Assert.Equal(2, seen.Count);
        Assert.All(seen.Values, handler =>
        {
            var sockets = Assert.IsType<SocketsHttpHandler>(handler);
            Assert.False(sockets.UseCookies);
            Assert.InRange(sockets.PooledConnectionLifetime, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(5));
        });
    }
}
