using HighTemplar.Engine;
using HighTemplar.Windows;
using Xunit;

namespace HighTemplar.Windows.Tests;

/// <summary>Deterministic tests for the UIA insert path: no assertion depends on how long anything took.</summary>
public class Pass2bUiaInsertTests
{
    sealed class Session : IDisposable { public void Dispose() { } }

    /// <summary>A focused element whose reads and write can be blocked or made unreadable.</summary>
    sealed class FakeEl : IUiaFocusedElement
    {
        public bool ValueReadable = true;
        public string Value = "";
        public ManualResetEventSlim? BlockSet;
        public int Sets;
        public bool TryGetIsPassword(out bool p) { p = false; return true; }
        public string ControlType => "Edit";
        public bool ValuePatternSupported => true;
        public bool TryGetReadOnly(out bool ro) { ro = false; return true; }
        // The same adapter rule as the FlaUI element: an unreadable value throws, it is never reported as empty.
        public string? ReadValue() => UiaLogic.ValueOrThrow(ValueReadable, Value);
        public void SetValue(string text) { Interlocked.Increment(ref Sets); BlockSet?.Wait(10_000); Value = text; }
    }

    static async Task WaitUntil(Func<bool> condition, string what)
    {
        var limit = DateTime.UtcNow + TimeSpan.FromSeconds(20); // a generous cap so a broken run fails instead of hanging
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < limit, $"gave up waiting for: {what}");
            await Task.Delay(5);
        }
    }

    // ---- finding 1: an unreadable value is unknown, never empty

    [Fact]
    public void ValueOrThrow_surfaces_an_unreadable_value_and_passes_a_readable_empty_one()
    {
        Assert.Throws<InvalidOperationException>(() => UiaLogic.ValueOrThrow(false, null));
        Assert.Throws<InvalidOperationException>(() => UiaLogic.ValueOrThrow(false, ""));
        Assert.Null(UiaLogic.ValueOrThrow(true, null));
        Assert.Equal("", UiaLogic.ValueOrThrow(true, ""));
    }

    [Fact]
    public void A_field_whose_value_cannot_be_read_is_never_overwritten()
    {
        var el = new FakeEl { ValueReadable = false, Value = "the user's existing text" };
        bool began = false;
        var outcome = UiaLogic.Insert(el, "hello", () => true, () => { began = true; return true; });
        Assert.Equal(UiaInsertOutcome.Failed, outcome);
        Assert.Equal(0, el.Sets);
        Assert.False(began);
    }

    [Fact]
    public void A_readback_that_cannot_be_read_after_the_write_is_written_unverified()
    {
        var el = new FakeEl();
        var outcome = UiaLogic.Insert(el, "hello", () => true, () => { el.ValueReadable = false; return true; });
        Assert.Equal(UiaInsertOutcome.WrittenUnverified, outcome);
    }

    // ---- finding 3: the destination must still be in front right before the write

    [Fact]
    public void A_destination_that_is_no_longer_in_front_is_not_written_and_does_not_start_the_write()
    {
        var el = new FakeEl(); bool began = false;
        Assert.Equal(UiaInsertOutcome.NotApplicable, UiaLogic.Insert(el, "hello", () => false, () => { began = true; return true; }));
        Assert.Equal(0, el.Sets);
        Assert.False(began);
    }

    [Fact]
    public void A_foreground_check_that_throws_fails_before_any_write()
    {
        var el = new FakeEl();
        Assert.Equal(UiaInsertOutcome.Failed, UiaLogic.Insert(el, "hello", () => throw new InvalidOperationException(), () => true));
        Assert.Equal(0, el.Sets);
    }

    // ---- finding 5: one atomic state for abandon versus write

    [Fact]
    public void The_gate_lets_exactly_one_side_win()
    {
        var a = new UiaWriteGate();
        Assert.True(a.TryBeginWrite());
        Assert.False(a.TryAbandon());   // the write started, so the caller can no longer claim "nothing was written"
        Assert.True(a.WriteStarted);

        var b = new UiaWriteGate();
        Assert.True(b.TryAbandon());
        Assert.False(b.TryBeginWrite()); // abandoned first, so the worker must not write
        Assert.True(b.IsAbandoned);
    }

    [Fact]
    public async Task Racing_the_worker_and_the_caller_never_gives_both_a_win()
    {
        for (int i = 0; i < 2000; i++)
        {
            var gate = new UiaWriteGate();
            bool begin = false, abandon = false;
            using var start = new ManualResetEventSlim(false);
            var t1 = Task.Run(() => { start.Wait(); begin = gate.TryBeginWrite(); });
            var t2 = Task.Run(() => { start.Wait(); abandon = gate.TryAbandon(); });
            start.Set();
            await Task.WhenAll(t1, t2);
            Assert.True(begin ^ abandon, $"iteration {i}: begin={begin} abandon={abandon}");
        }
    }

    // ---- finding 9: the status to outcome mapping, with the real worker and a fake element

    static (UiaThreadWorker<Session> Worker, Func<Session, IUiaFocusedElement?> Focus) Rig(FakeEl el, Action? beforeFocus = null) =>
        (new UiaThreadWorker<Session>(() => new Session()), _ => { beforeFocus?.Invoke(); return el; });

    [Fact]
    public async Task A_completed_write_that_reads_back_is_confirmed()
    {
        var el = new FakeEl();
        var (worker, focus) = Rig(el);
        using var disposeWorker = worker;
        Assert.Equal(UiaInsertOutcome.Confirmed, await UiaInsertRunner.RunAsync(worker, focus, "hello", () => true, TimeSpan.FromSeconds(30), default));
        Assert.Equal(1, el.Sets);
    }

    [Fact]
    public async Task A_request_that_times_out_before_the_write_is_failed_and_the_late_job_never_writes()
    {
        using var release = new ManualResetEventSlim(false);
        var el = new FakeEl();
        var (worker, focus) = Rig(el, () => release.Wait(10_000)); // the worker is stuck reading the focused element
        using var disposeWorker = worker;
        var outcome = await UiaInsertRunner.RunAsync(worker, focus, "hello", () => true, TimeSpan.FromMilliseconds(100), default);
        Assert.Equal(UiaInsertOutcome.Failed, outcome); // nothing written, so the caller may paste
        release.Set();
        await WaitUntil(() => !worker.Wedged, "the stuck job to finish");
        Assert.Equal(0, el.Sets); // the abandoned job saw the gate and did not write late
    }

    [Fact]
    public async Task A_request_that_times_out_inside_the_write_is_written_unverified()
    {
        using var release = new ManualResetEventSlim(false);
        var el = new FakeEl { BlockSet = release };
        var (worker, focus) = Rig(el);
        using var disposeWorker = worker;
        var outcome = await UiaInsertRunner.RunAsync(worker, focus, "hello", () => true, TimeSpan.FromMilliseconds(100), default);
        Assert.Equal(UiaInsertOutcome.WrittenUnverified, outcome); // the write was issued: the text may be there, never paste again
        Assert.Equal(1, el.Sets);
        release.Set();
        await WaitUntil(() => !worker.Wedged, "the blocked write to finish");
    }

    [Fact]
    public async Task A_wedged_worker_fails_immediately_without_writing()
    {
        using var release = new ManualResetEventSlim(false);
        var el = new FakeEl();
        using var worker = new UiaThreadWorker<Session>(() => new Session());
        var hung = await worker.RunAsync(_ => { release.Wait(10_000); return 1; }, TimeSpan.FromMilliseconds(100));
        Assert.Equal(UiaCallStatus.TimedOut, hung.Status);
        Assert.Equal(UiaInsertOutcome.Failed, await UiaInsertRunner.RunAsync(worker, _ => el, "hello", () => true, TimeSpan.FromSeconds(30), default));
        Assert.Equal(0, el.Sets);
        release.Set();
        await WaitUntil(() => !worker.Wedged, "the hung call to finish");
    }

    [Fact]
    public async Task Cancelling_before_the_write_returns_failed_instead_of_throwing_and_never_writes_late()
    {
        using var release = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        var el = new FakeEl();
        var (worker, focus) = Rig(el, () => { entered.Set(); release.Wait(10_000); });
        using var disposeWorker = worker;
        using var cts = new CancellationTokenSource();
        var run = UiaInsertRunner.RunAsync(worker, focus, "hello", () => true, TimeSpan.FromSeconds(30), cts.Token);
        await WaitUntil(() => entered.IsSet, "the worker to start reading the focused element");
        cts.Cancel();
        Assert.Equal(UiaInsertOutcome.Failed, await run);
        release.Set();
        await WaitUntil(() => !worker.Wedged, "the stuck job to finish");
        Assert.Equal(0, el.Sets);
    }

    [Fact]
    public async Task Cancelling_after_the_write_started_reports_written_unverified()
    {
        using var release = new ManualResetEventSlim(false);
        var el = new FakeEl { BlockSet = release };
        var (worker, focus) = Rig(el);
        using var disposeWorker = worker;
        using var cts = new CancellationTokenSource();
        var run = UiaInsertRunner.RunAsync(worker, focus, "hello", () => true, TimeSpan.FromSeconds(30), cts.Token);
        await WaitUntil(() => el.Sets == 1, "the write to start");
        cts.Cancel();
        Assert.Equal(UiaInsertOutcome.WrittenUnverified, await run);
        release.Set();
        await WaitUntil(() => !worker.Wedged, "the blocked write to finish");
    }

    // ---- finding 2: slot wait and run share one deadline

    [Fact]
    public async Task A_request_that_used_its_whole_bound_waiting_for_the_slot_never_starts()
    {
        TimeSpan now = TimeSpan.Zero;
        using var release = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        using var worker = new UiaThreadWorker<Session>(() => new Session(), "test", () => now);
        var first = worker.RunAsync(_ => { entered.Set(); release.Wait(10_000); return 1; }, TimeSpan.FromSeconds(60));
        await WaitUntil(() => entered.IsSet, "the first job to occupy the slot");

        int ran = 0;
        var second = worker.RunAsync(_ => { Interlocked.Increment(ref ran); return 2; }, TimeSpan.FromSeconds(10)); // waiting for the slot
        now = TimeSpan.FromSeconds(11); // the bound has passed (fake clock) before the slot frees up
        release.Set();

        Assert.Equal(UiaCallStatus.Completed, (await first).Status);
        Assert.Equal(UiaCallStatus.TimedOut, (await second).Status);
        Assert.Equal(0, ran); // it got the slot with no time left and was not started
        Assert.False(worker.Wedged);
        Assert.Equal(UiaCallStatus.Completed, (await worker.RunAsync(_ => 3, TimeSpan.FromSeconds(10))).Status); // the slot was handed back
    }

    [Fact]
    public async Task A_request_with_time_left_after_the_slot_wait_still_runs()
    {
        TimeSpan now = TimeSpan.Zero;
        using var release = new ManualResetEventSlim(false);
        using var entered = new ManualResetEventSlim(false);
        using var worker = new UiaThreadWorker<Session>(() => new Session(), "test", () => now);
        var first = worker.RunAsync(_ => { entered.Set(); release.Wait(10_000); return 1; }, TimeSpan.FromSeconds(60));
        await WaitUntil(() => entered.IsSet, "the first job to occupy the slot");
        var second = worker.RunAsync(_ => 2, TimeSpan.FromSeconds(10));
        now = TimeSpan.FromSeconds(4);
        release.Set();
        await first;
        var r = await second;
        Assert.Equal(UiaCallStatus.Completed, r.Status);
        Assert.Equal(2, r.Value);
    }
}
