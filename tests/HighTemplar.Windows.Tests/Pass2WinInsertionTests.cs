using System.Collections.Concurrent;
using System.Diagnostics;
using HighTemplar.Engine;
using HighTemplar.Windows;
using Xunit;

namespace HighTemplar.Windows.Tests;

public class Pass2WinInsertionTests
{
    sealed class Targets(TargetInfo t) : ITargetService
    {
        public Task<TargetInfo> CaptureAsync(CancellationToken ct) => Task.FromResult(t);
        public Task<TargetInfo> ObserveAsync(TargetInfo c, CancellationToken ct) => Task.FromResult(t);
    }

    sealed class Inserter(Func<UiaInsertOutcome> run) : IUiaInserter
    {
        public int Calls;
        public UiaInsertOutcome TryInsertIntoEmptyField(string text) { Interlocked.Increment(ref Calls); return run(); }
    }

    static readonly AppProfile[] PasteProfiles = [new("fancyapp", TargetClass.PlainEditor)];
    static readonly AppProfile[] UiaProfiles = [new("fancyapp", TargetClass.PlainEditor, AllowUiaValue: true)];
    static TargetInfo Target() => new() { WindowHandle = 5, ProcessId = 9, ProcessName = "fancyapp", SupportsUiaValue = true, Class = TargetClass.PlainEditor };
    static InsertionRequest Req(ClipboardPolicy p = ClipboardPolicy.KeepDictatedText) => new(Target(), "synthetic dictated words", p, Guid.NewGuid());

    sealed class Rig
    {
        public readonly FakeClipboardNative Native = new();
        public readonly List<PasteChord> Sent = [];
        public HashSet<int> Down = [];
        public Func<int, bool> KeyDown = _ => false;
        public nint Foreground = 5;
        public int Polls;
        public TimeSpan UiaTimeout = TimeSpan.FromSeconds(3);
        public bool SendOk = true;

        public WinInsertionService Build(IUiaInserter? uia = null, bool uiaProfile = false, Func<TimeSpan, CancellationToken, Task>? delay = null, TargetInfo? target = null) =>
            new(new Targets(target ?? Target()), new ClipboardAccess(Native, (_, _) => Task.CompletedTask), uiaProfile ? UiaProfiles : PasteProfiles, uia, new InsertionSeams
            {
                KeyDown = vk => KeyDown(vk),
                Foreground = () => Foreground,
                SendChord = c => { Sent.Add(c); return SendOk; },
                Delay = delay ?? ((_, _) => { Polls++; return Task.CompletedTask; }),
                UiaTimeout = UiaTimeout
            });
    }

    [Fact]
    public async Task Preserve_previous_policy_puts_the_previous_clipboard_text_back_after_the_paste()
    {
        var rig = new Rig();
        rig.Native.Stored = "my earlier clipboard";
        var r = await rig.Build().InsertAsync(Req(ClipboardPolicy.PreservePreviousText), default);
        Assert.Equal(new[] { PasteChord.CtrlV }, rig.Sent);
        Assert.Equal(InsertionOutcome.Unconfirmed, r.Outcome);
        Assert.Equal(ReasonCode.ClipboardRestored, r.ClipboardReason);
        Assert.Equal("my earlier clipboard", rig.Native.Stored);
    }

    [Fact]
    public async Task Keep_dictated_policy_leaves_the_dictated_text_on_the_clipboard()
    {
        var rig = new Rig();
        rig.Native.Stored = "my earlier clipboard";
        await rig.Build().InsertAsync(Req(ClipboardPolicy.KeepDictatedText), default);
        Assert.Equal("synthetic dictated words", rig.Native.Stored);
    }

    [Fact]
    public async Task An_alt_key_that_stays_down_stops_the_paste_and_leaves_the_text_on_the_clipboard()
    {
        var rig = new Rig { KeyDown = vk => vk == Native.VkMenu };
        var r = await rig.Build().InsertAsync(Req(), default);
        Assert.Empty(rig.Sent);
        Assert.Equal(InsertionOutcome.CopiedOnly, r.Outcome);
        Assert.Equal(ReasonCode.InsertionFailed, r.Reason);
        Assert.Contains("Alt", r.Message);
        Assert.Contains("Ctrl+V", r.Message);
        Assert.Equal("synthetic dictated words", rig.Native.Stored);
        Assert.Equal(40, rig.Polls); // 400 ms of 10 ms polls, then give up
    }

    [Fact]
    public async Task A_modifier_released_during_the_wait_lets_the_paste_go_exactly_once_after_the_release()
    {
        var rig = new Rig();
        int polls = 0;
        rig.KeyDown = vk => vk == Native.VkMenu && polls < 10;
        var svc = rig.Build(delay: (_, _) => { polls++; return Task.CompletedTask; });
        var r = await svc.InsertAsync(Req(), default);
        Assert.Equal([PasteChord.CtrlV], rig.Sent);
        Assert.True(polls >= 10);
        Assert.Equal(InsertionOutcome.Unconfirmed, r.Outcome);
    }

    [Fact]
    public async Task Shift_or_the_windows_key_held_with_ctrl_v_waits_but_ctrl_itself_is_part_of_the_chord()
    {
        var shiftHeld = new Rig { KeyDown = vk => vk == Native.VkShift };
        var r1 = await shiftHeld.Build().InsertAsync(Req(), default);
        Assert.Empty(shiftHeld.Sent);
        Assert.Equal(InsertionOutcome.CopiedOnly, r1.Outcome);

        var winHeld = new Rig { KeyDown = vk => vk == Native.VkLWin };
        await winHeld.Build().InsertAsync(Req(), default);
        Assert.Empty(winHeld.Sent);

        var ctrlHeld = new Rig { KeyDown = vk => vk == Native.VkControl }; // the hotkey's Ctrl still down: expected
        await ctrlHeld.Build().InsertAsync(Req(), default);
        Assert.Equal([PasteChord.CtrlV], ctrlHeld.Sent);
        Assert.Equal(0, ctrlHeld.Polls);
    }

    [Theory]
    [InlineData(PasteChord.CtrlV, new ushort[] { 0x10, 0x12, 0x5B, 0x5C })]
    [InlineData(PasteChord.CtrlShiftV, new ushort[] { 0x12, 0x5B, 0x5C })]
    [InlineData(PasteChord.ShiftInsert, new ushort[] { 0x11, 0x12, 0x5B, 0x5C })]
    public void Every_modifier_outside_the_chord_is_reported_when_held(PasteChord chord, ushort[] expected) =>
        Assert.Equal(expected, KeyboardGuard.HeldExtraModifiers(chord, _ => true).OrderBy(x => x).ToArray());

    [Fact]
    public void The_paste_chords_are_built_in_the_exact_press_and_release_order()
    {
        static string Describe(PasteChord c) => string.Join(" ", KeyboardGuard.BuildInputs(c).Select(i => $"{i.Ki.Vk:X2}{((i.Ki.Flags & Native.KeyUp) != 0 ? "^" : "v")}{((i.Ki.Flags & Native.KeyExtended) != 0 ? "e" : "")}"));
        Assert.Equal("11v 56v 56^ 11^", Describe(PasteChord.CtrlV));
        Assert.Equal("11v 10v 56v 56^ 10^ 11^", Describe(PasteChord.CtrlShiftV));
        Assert.Equal("10v 2Dve 2D^e 10^", Describe(PasteChord.ShiftInsert)); // Insert must be an extended key or it can read as Numpad0
    }

    [Fact]
    public async Task A_foreground_change_after_the_clipboard_work_blocks_the_keystrokes()
    {
        var rig = new Rig { Foreground = 77 };
        var r = await rig.Build().InsertAsync(Req(), default);
        Assert.Empty(rig.Sent);
        Assert.Equal(InsertionOutcome.Held, r.Outcome);
        Assert.Equal(ReasonCode.TargetWindowChanged, r.Reason);
        Assert.Equal("synthetic dictated words", rig.Native.Stored);
    }

    [Fact]
    public async Task A_uia_write_that_could_not_be_verified_is_never_pasted_a_second_time()
    {
        var rig = new Rig();
        var uia = new Inserter(() => UiaInsertOutcome.WrittenUnverified);
        var r = await rig.Build(uia, uiaProfile: true).InsertAsync(Req(), default);
        Assert.Empty(rig.Sent);
        Assert.Equal(InsertionOutcome.Unconfirmed, r.Outcome);
        Assert.Equal(InsertionStrategy.UiaValue, r.Strategy);
        Assert.Equal("synthetic dictated words", rig.Native.Stored); // recovery copy only
    }

    [Theory]
    [InlineData(UiaInsertOutcome.NotApplicable)]
    [InlineData(UiaInsertOutcome.Failed)]
    public async Task A_uia_write_that_did_not_happen_still_falls_back_to_paste(UiaInsertOutcome outcome)
    {
        var rig = new Rig();
        var r = await rig.Build(new Inserter(() => outcome), uiaProfile: true).InsertAsync(Req(), default);
        Assert.True(rig.Sent.Count == 1, $"{r.Outcome} {r.Reason} {r.Message}");
        Assert.Equal(InsertionOutcome.Unconfirmed, r.Outcome);
    }

    [Fact]
    public async Task A_hung_uia_write_is_abandoned_without_pasting_and_releases_the_gate()
    {
        using var release = new ManualResetEventSlim(false);
        int call = 0;
        var uia = new Inserter(() => { if (Interlocked.Increment(ref call) == 1) release.Wait(10_000); return UiaInsertOutcome.Confirmed; });
        var rig = new Rig { UiaTimeout = TimeSpan.FromMilliseconds(150) };
        var svc = rig.Build(uia, uiaProfile: true);
        // The inserter is blocked until released below: InsertAsync returning at all is the proof that the outer bound abandoned it.
        var first = await svc.InsertAsync(Req(), default);
        Assert.False(release.IsSet);
        Assert.Equal(InsertionOutcome.Unconfirmed, first.Outcome);
        Assert.Empty(rig.Sent); // the write may still land: no paste

        var second = await svc.InsertAsync(Req(), default); // the gate is free again
        Assert.Equal(InsertionOutcome.Confirmed, second.Outcome);
        release.Set();
    }

    [Fact]
    public async Task A_held_take_whose_clipboard_write_failed_does_not_claim_the_text_is_recoverable_on_the_clipboard()
    {
        var rig = new Rig();
        rig.Native.OpenOk = false;
        var changed = Target() with { WindowHandle = 6 }; // observed window differs from the captured one
        var r = await rig.Build(target: changed).InsertAsync(Req(), default);
        Assert.Equal(InsertionOutcome.Held, r.Outcome);
        Assert.Contains("could not be copied", r.Message);
    }

    [Fact]
    public async Task A_copy_only_take_that_cannot_reach_the_clipboard_says_so()
    {
        var rig = new Rig();
        rig.Native.OpenOk = false;
        var r = await rig.Build().InsertAsync(Req(ClipboardPolicy.CopyOnly), default);
        Assert.Equal(InsertionOutcome.Failed, r.Outcome);
        Assert.Contains("not copied", r.Message);
        Assert.Contains("recovery", r.Message);

        var copy = await rig.Build().CopyAsync("x", default);
        Assert.Equal(InsertionOutcome.Failed, copy.Outcome);
        Assert.NotEmpty(copy.Message);
    }

    [Fact]
    public async Task Insertion_does_not_block_a_pumping_caller_while_the_clipboard_is_busy()
    {
        var rig = new Rig();
        rig.Native.OpenOk = false; // every attempt fails, and the retry delay below is held open by the test
        var retryWait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var svc = new WinInsertionService(new Targets(Target()), new ClipboardAccess(rig.Native, (_, _) => retryWait.Task), PasteProfiles, null, new InsertionSeams { Foreground = () => 5, SendChord = _ => true });
        using var pump = new Pump();
        var insert = pump.Run(() => svc.InsertAsync(Req(ClipboardPolicy.CopyOnly), default));
        // While the insert is parked in its clipboard retry wait, the pumping thread must keep running our work. Each heartbeat is
        // posted to the pump and must complete while the insert is still pending: ordering, not elapsed time.
        for (int beat = 0; beat < 10; beat++)
        {
            var done = new TaskCompletionSource();
            pump.Post(() => done.SetResult());
            Assert.Same(done.Task, await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(30)))); // a blocked pump would never answer
            Assert.False(insert.IsCompleted, $"heartbeat {beat} only ran after the insert had finished");
        }
        retryWait.SetResult();
        var r = await insert;
        Assert.Equal(InsertionOutcome.Failed, r.Outcome);
    }

    /// <summary>A single dedicated thread with a message queue and a SynchronizationContext, like a UI thread.</summary>
    sealed class Pump : IDisposable
    {
        readonly BlockingCollection<Action> queue = [];
        readonly Thread thread;
        sealed class Ctx(Pump p) : SynchronizationContext { public override void Post(SendOrPostCallback d, object? s) => p.queue.Add(() => d(s)); }
        public Pump()
        {
            thread = new(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new Ctx(this));
                foreach (var a in queue.GetConsumingEnumerable()) a();
            }) { IsBackground = true };
            thread.Start();
        }
        public void Post(Action a) => queue.Add(a);
        public Task<T> Run<T>(Func<Task<T>> f)
        {
            var tcs = new TaskCompletionSource<T>();
            queue.Add(async () => { try { tcs.SetResult(await f()); } catch (Exception e) { tcs.SetException(e); } });
            return tcs.Task;
        }
        public void Dispose() => queue.CompleteAdding();
    }
}
