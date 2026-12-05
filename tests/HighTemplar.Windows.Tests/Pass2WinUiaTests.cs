using System.Diagnostics;
using HighTemplar.Engine;
using HighTemplar.Windows;
using Xunit;

namespace HighTemplar.Windows.Tests;

public class Pass2WinUiaWorkerTests
{
    sealed class Session : IDisposable
    {
        public int CreatedOn = Environment.CurrentManagedThreadId;
        public ApartmentState Apartment = Thread.CurrentThread.GetApartmentState();
        public bool Disposed; public int DisposedOn;
        public void Dispose() { Disposed = true; DisposedOn = Environment.CurrentManagedThreadId; }
    }

    [Fact]
    public void The_session_is_created_lazily_on_a_dedicated_mta_thread_not_on_the_sta_caller()
    {
        var sessions = new List<Session>();
        using var worker = new UiaThreadWorker<Session>(() => { var s = new Session(); lock (sessions) sessions.Add(s); return s; });
        Assert.Empty(sessions); // nothing is created by constructing the worker
        int callerThread = 0; ApartmentState callerApt = default; int workThread1 = 0, workThread2 = 0;
        var t = new Thread(() =>
        {
            callerThread = Environment.CurrentManagedThreadId; callerApt = Thread.CurrentThread.GetApartmentState();
            workThread1 = worker.RunAsync(_ => Environment.CurrentManagedThreadId, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult().Value;
            workThread2 = worker.RunAsync(_ => Environment.CurrentManagedThreadId, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult().Value;
        });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        Assert.Equal(ApartmentState.STA, callerApt);
        Assert.Single(sessions);
        Assert.Equal(ApartmentState.MTA, sessions[0].Apartment);
        Assert.NotEqual(callerThread, sessions[0].CreatedOn);
        Assert.Equal(sessions[0].CreatedOn, workThread1);
        Assert.Equal(workThread1, workThread2); // one long-lived thread
    }

    [Fact]
    public async Task A_hung_call_flags_the_worker_and_later_calls_fail_immediately_without_running()
    {
        using var release = new ManualResetEventSlim(false);
        int ran = 0;
        using var worker = new UiaThreadWorker<Session>(() => new Session());
        var first = await worker.RunAsync(_ => { Interlocked.Increment(ref ran); release.Wait(10_000); return 1; }, TimeSpan.FromMilliseconds(100));
        Assert.Equal(UiaCallStatus.TimedOut, first.Status);
        Assert.True(worker.Wedged);

        for (int i = 0; i < 20; i++)
        {
            // Each call returns Wedged while the hung call is still blocked (release is unset): it did not wait behind it.
            var r = await worker.RunAsync(_ => { Interlocked.Increment(ref ran); return 2; }, TimeSpan.FromSeconds(5));
            Assert.Equal(UiaCallStatus.Wedged, r.Status);
            Assert.False(release.IsSet);
        }
        Assert.Equal(1, ran); // nothing queued behind the hung call, no extra thread blocked

        release.Set();
        for (int i = 0; i < 100 && worker.Wedged; i++) await Task.Delay(20);
        Assert.False(worker.Wedged);
        var again = await worker.RunAsync(_ => 3, TimeSpan.FromSeconds(5));
        Assert.Equal(UiaCallStatus.Completed, again.Status);
        Assert.Equal(3, again.Value);
    }

    [Fact]
    public async Task Cancelling_during_a_hung_call_completes_promptly()
    {
        using var release = new ManualResetEventSlim(false);
        using var worker = new UiaThreadWorker<Session>(() => new Session());
        using var cts = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.RunAsync(_ => { release.Wait(10_000); return 1; }, TimeSpan.FromSeconds(30), cts.Token));
        Assert.False(release.IsSet); // cancelled while the work was still hung, long before its 30 s bound
        release.Set();
    }

    [Fact]
    public async Task A_session_that_fails_to_start_faults_the_call_and_is_retried_next_time()
    {
        int attempts = 0;
        using var worker = new UiaThreadWorker<Session>(() => ++attempts == 1 ? throw new InvalidOperationException("com not ready") : new Session());
        var a = await worker.RunAsync(_ => 1, TimeSpan.FromSeconds(5));
        Assert.Equal(UiaCallStatus.Faulted, a.Status);
        var b = await worker.RunAsync(_ => 2, TimeSpan.FromSeconds(5));
        Assert.Equal(UiaCallStatus.Completed, b.Status);
    }

    [Fact]
    public async Task Disposing_the_worker_disposes_the_session_on_the_worker_thread()
    {
        Session? s = null;
        var worker = new UiaThreadWorker<Session>(() => s = new Session());
        await worker.RunAsync(_ => 1, TimeSpan.FromSeconds(5));
        worker.Dispose();
        Assert.True(s!.Disposed);
        Assert.Equal(s.CreatedOn, s.DisposedOn);
        Assert.Equal(UiaCallStatus.Disposed, (await worker.RunAsync(_ => 1, TimeSpan.FromSeconds(1))).Status);
    }
}

public class Pass2WinUiaLogicTests
{
    sealed class El : IUiaFocusedElement
    {
        public bool PasswordKnown = true, Password, ValueSupported = true, ReadOnlyKnown = true, ReadOnly;
        public string Type = "Edit", Value = "";
        public bool ReadThrows, SetThrows, SetApplies = true, ReadBackDiffers, ReadThrowsAfterSet;
        public int Sets; bool set;
        public bool TryGetIsPassword(out bool p) { p = Password; return PasswordKnown; }
        public string ControlType => Type;
        public bool ValuePatternSupported => ValueSupported;
        public bool TryGetReadOnly(out bool ro) { ro = ReadOnly; return ReadOnlyKnown; }
        public string? ReadValue()
        {
            if (ReadThrows || (set && ReadThrowsAfterSet)) throw new InvalidOperationException();
            return set && ReadBackDiffers ? Value + "!" : Value;
        }
        public void SetValue(string text) { Sets++; set = true; if (SetApplies) Value = text; if (SetThrows) throw new InvalidOperationException(); }
    }

    static UiaInsertOutcome Insert(El el, bool abandoned = false, Action? started = null, bool foreground = true) =>
        UiaLogic.Insert(el, "hello", () => foreground, () => { if (abandoned) return false; started?.Invoke(); return true; });

    [Fact]
    public void A_missing_IsPassword_property_is_no_answer_not_a_safe_field()
    {
        var e = UiaLogic.Read(new El { PasswordKnown = false, Type = "Pane" });
        Assert.False(e.Known);
        Assert.True(UiaLogic.Read(new El { Password = true }) is { Known: true, IsPassword: true });
        Assert.True(UiaLogic.Read(new El()) is { Known: true, IsPassword: false, ControlType: "Edit" });
        Assert.False(UiaLogic.Read(null).Known);
    }

    [Fact]
    public void An_unreadable_IsReadOnly_never_reports_a_writable_field() =>
        Assert.False(UiaLogic.Read(new El { ReadOnlyKnown = false }).SupportsValueWrite);

    [Fact]
    public void A_throwing_provider_is_unknown_not_safe() => Assert.False(UiaLogic.Read(new ThrowingEl()).Known);

    sealed class ThrowingEl : IUiaFocusedElement
    {
        public bool TryGetIsPassword(out bool p) => throw new InvalidOperationException();
        public string ControlType => "";
        public bool ValuePatternSupported => false;
        public bool TryGetReadOnly(out bool r) => throw new InvalidOperationException();
        public string? ReadValue() => null;
        public void SetValue(string t) { }
    }

    [Fact]
    public void A_write_that_reads_back_identical_is_confirmed()
    {
        var el = new El(); bool started = false;
        Assert.Equal(UiaInsertOutcome.Confirmed, Insert(el, started: () => started = true));
        Assert.True(started);
    }

    [Fact]
    public void A_write_whose_readback_differs_is_written_unverified_not_failed()
    {
        Assert.Equal(UiaInsertOutcome.WrittenUnverified, Insert(new El { ReadBackDiffers = true }));
        Assert.Equal(UiaInsertOutcome.WrittenUnverified, Insert(new El { ReadThrowsAfterSet = true }));
    }

    [Fact]
    public void A_provider_that_throws_from_SetValue_is_failed_only_when_the_field_is_still_empty()
    {
        Assert.Equal(UiaInsertOutcome.Failed, Insert(new El { SetThrows = true, SetApplies = false }));
        Assert.Equal(UiaInsertOutcome.WrittenUnverified, Insert(new El { SetThrows = true, SetApplies = true }));
    }

    [Fact]
    public void Unknown_password_state_a_non_empty_field_or_a_read_only_field_is_never_written()
    {
        foreach (var el in new[] { new El { PasswordKnown = false }, new El { Password = true }, new El { Value = "x" }, new El { ReadOnly = true }, new El { ReadOnlyKnown = false }, new El { ValueSupported = false } })
        {
            Assert.Equal(UiaInsertOutcome.NotApplicable, Insert(el));
            Assert.Equal(0, el.Sets);
        }
        var failing = new El { ReadThrows = true };
        Assert.Equal(UiaInsertOutcome.Failed, Insert(failing));
        Assert.Equal(0, failing.Sets);
    }

    [Fact]
    public void A_request_the_caller_abandoned_never_lands_late()
    {
        var el = new El();
        Assert.Equal(UiaInsertOutcome.NotApplicable, Insert(el, abandoned: true));
        Assert.Equal(0, el.Sets);
    }
}

public class Pass2WinProtectionResolutionTests
{
    static readonly UiaEvidence None = new(false, false, false, "");

    [Theory]
    [InlineData(TargetClass.BrowserEditable, "Pane")]
    [InlineData(TargetClass.ElectronEditor, "Group")]
    [InlineData(TargetClass.Unknown, "Custom")]
    public void A_web_like_window_whose_focused_element_is_a_generic_container_is_unverified(TargetClass cls, string type) =>
        Assert.Equal((false, true), ControlHeuristics.ResolveProtection(cls, false, true, new(true, false, false, type), true));

    [Theory]
    [InlineData(TargetClass.BrowserEditable, "Edit")]
    [InlineData(TargetClass.ElectronEditor, "ComboBox")]
    [InlineData(TargetClass.Unknown, "Document")]
    [InlineData(TargetClass.PlainEditor, "Pane")]
    public void An_edit_like_answer_or_a_classic_win32_host_stays_verified(TargetClass cls, string type) =>
        Assert.Equal((false, false), ControlHeuristics.ResolveProtection(cls, false, true, new(true, false, true, type), true));

    [Theory]
    [InlineData(TargetClass.Unknown)]
    [InlineData(TargetClass.BrowserEditable)]
    [InlineData(TargetClass.ElectronEditor)]
    public void No_uia_answer_is_unverified_for_every_host_that_is_not_a_classic_win32_class(TargetClass cls) =>
        Assert.Equal((false, true), ControlHeuristics.ResolveProtection(cls, false, true, None, true));

    [Theory]
    [InlineData(TargetClass.PlainEditor)]
    [InlineData(TargetClass.Word)]
    [InlineData(TargetClass.WindowsTerminal)]
    public void Classic_win32_hosts_with_no_uia_answer_keep_the_win32_check(TargetClass cls) =>
        Assert.Equal((false, false), ControlHeuristics.ResolveProtection(cls, false, true, None, true));
}

public class Pass2WinTargetReadTests
{
    sealed class SyncProbe(Func<UiaEvidence> read) : IUiaProbe
    {
        public int Calls;
        public UiaEvidence ReadFocused() { Interlocked.Increment(ref Calls); return read(); }
    }

    sealed class AsyncProbe(Func<CancellationToken, Task<UiaEvidence>> read) : IUiaProbe, IUiaProbeAsync
    {
        public UiaEvidence ReadFocused() => throw new InvalidOperationException("the async form must be preferred");
        public Task<UiaEvidence> ReadFocusedAsync(CancellationToken ct) => read(ct);
    }

    static UiaEvidence Field => new(true, false, true, "Edit");

    [Fact]
    public async Task A_hung_synchronous_probe_is_asked_once_not_once_per_capture_and_the_caller_is_not_blocked()
    {
        using var release = new ManualResetEventSlim(false);
        var probe = new SyncProbe(() => { release.Wait(10_000); return Field; });
        var svc = new WinTargetService(1, uia: probe, uiaTimeout: TimeSpan.FromMilliseconds(100));
        var sw = Stopwatch.StartNew();
        var first = svc.ReadUiaBoundedAsync(default);
        // The probe blocks for 10 s; the call returning at all, well inside that, shows it did not block the caller.
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), "the call itself must return without waiting for the probe");
        Assert.False(release.IsSet);
        Assert.False((await first).Known);
        for (int i = 0; i < 20; i++) Assert.False((await svc.ReadUiaBoundedAsync(default)).Known);
        Assert.Equal(1, probe.Calls); // no pile-up of blocked pool workers
        release.Set();
        for (int i = 0; i < 100; i++) { if ((await svc.ReadUiaBoundedAsync(default)).Known) break; await Task.Delay(20); }
        Assert.True((await svc.ReadUiaBoundedAsync(default)).Known); // recovered once the stuck read returned
    }

    [Fact]
    public async Task The_async_probe_is_preferred_and_cancellation_ends_a_hung_read_promptly()
    {
        var probe = new AsyncProbe(ct => Task.Delay(Timeout.Infinite, ct).ContinueWith<UiaEvidence>(_ => Field, ct));
        var svc = new WinTargetService(1, uia: probe, uiaTimeout: TimeSpan.FromSeconds(30));
        using var cts = new CancellationTokenSource(100);
        // The read's own bound is 30 s: ending by cancellation inside a generous 20 s shows the token, not the timeout, ended it.
        var read = svc.ReadUiaBoundedAsync(cts.Token);
        Assert.Same(read, await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(20))));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);

        var ok = new WinTargetService(1, uia: new AsyncProbe(_ => Task.FromResult(Field)));
        Assert.True((await ok.ReadUiaBoundedAsync(default)).Known);
    }

    [Fact]
    public async Task A_probe_that_throws_or_times_out_is_unknown_never_safe()
    {
        var throwing = new WinTargetService(1, uia: new SyncProbe(() => throw new InvalidOperationException()));
        Assert.False((await throwing.ReadUiaBoundedAsync(default)).Known);
        var slowAsync = new WinTargetService(1, uia: new AsyncProbe(async _ => { await Task.Delay(5000); return Field; }), uiaTimeout: TimeSpan.FromMilliseconds(80));
        Assert.False((await slowAsync.ReadUiaBoundedAsync(default)).Known);
    }
}
