using HighTemplar.Engine;
using HighTemplar.Windows;
using Xunit;

namespace HighTemplar.Windows.Tests;

public class Pass2bInsertionServiceTests
{
    sealed class Targets(TargetInfo t) : ITargetService
    {
        public Task<TargetInfo> CaptureAsync(CancellationToken ct) => Task.FromResult(t);
        public Task<TargetInfo> ObserveAsync(TargetInfo c, CancellationToken ct) => Task.FromResult(t);
    }

    /// <summary>Async inserter whose behaviour is supplied by the test; it also satisfies the synchronous contract.</summary>
    sealed class AsyncInserter(Func<Func<bool>, CancellationToken, Task<UiaInsertOutcome>> run) : IUiaInserter, IUiaInserterAsync
    {
        public int Calls;
        public Task<UiaInsertOutcome> TryInsertIntoEmptyFieldAsync(string text, Func<bool> targetStillForeground, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return run(targetStillForeground, ct);
        }
        public UiaInsertOutcome TryInsertIntoEmptyField(string text) => throw new InvalidOperationException("the async form must be preferred");
    }

    static readonly AppProfile[] UiaProfiles = [new("fancyapp", TargetClass.PlainEditor, AllowUiaValue: true)];
    static readonly AppProfile[] PasteProfiles = [new("fancyapp", TargetClass.PlainEditor)];
    static TargetInfo Target(string controlKey = "") => new() { WindowHandle = 5, ProcessId = 9, ProcessName = "fancyapp", SupportsUiaValue = true, Class = TargetClass.PlainEditor, ControlKey = controlKey };
    static InsertionRequest Req(TargetInfo? t = null) => new(t ?? Target(), "synthetic dictated words", ClipboardPolicy.KeepDictatedText, Guid.NewGuid());

    sealed class Rig
    {
        public readonly FakeClipboardNative Native = new();
        public readonly List<PasteChord> Sent = [];
        public nint Foreground = 5;
        public Func<nint, (string Key, bool Password)> Control = _ => ("", false);
        public TimeSpan UiaTimeout = TimeSpan.FromMilliseconds(100);
        public TimeSpan Grace = TimeSpan.FromSeconds(20); // only reached when the inserter answers; generous so a slow runner cannot flip the result

        public WinInsertionService Build(IUiaInserter? uia = null, bool uiaProfile = false, TargetInfo? target = null) =>
            new(new Targets(target ?? Target()), new ClipboardAccess(Native, (_, _) => Task.CompletedTask), uiaProfile ? UiaProfiles : PasteProfiles, uia, new InsertionSeams
            {
                KeyDown = _ => false,
                Foreground = () => Foreground,
                SendChord = c => { Sent.Add(c); return true; },
                Delay = (_, _) => Task.CompletedTask,
                UiaTimeout = UiaTimeout,
                UiaCancelGrace = Grace,
                FocusedControl = h => Control(h)
            });
    }

    // ---- finding 3

    [Fact]
    public async Task A_destination_that_is_no_longer_in_front_is_never_handed_to_the_uia_inserter()
    {
        var rig = new Rig { Foreground = 77 };
        var uia = new AsyncInserter((_, _) => Task.FromResult(UiaInsertOutcome.Confirmed));
        var r = await rig.Build(uia, uiaProfile: true).InsertAsync(Req(), default);
        Assert.Equal(0, uia.Calls);
        Assert.Equal(InsertionOutcome.Held, r.Outcome);
        Assert.Equal(ReasonCode.TargetWindowChanged, r.Reason);
        Assert.Empty(rig.Sent);
        Assert.Equal("synthetic dictated words", rig.Native.Stored); // recoverable copy only
    }

    [Fact]
    public async Task The_inserter_gets_a_check_that_follows_the_live_foreground_window()
    {
        var rig = new Rig();
        bool before = false, after = true;
        var uia = new AsyncInserter((guard, _) =>
        {
            before = guard();
            rig.Foreground = 99; // the user switched windows while the request was queued
            after = guard();
            return Task.FromResult(UiaInsertOutcome.NotApplicable);
        });
        await rig.Build(uia, uiaProfile: true).InsertAsync(Req(), default);
        Assert.True(before);
        Assert.False(after);
    }

    // ---- finding 2

    [Fact]
    public async Task The_outer_bound_cancels_the_request_so_an_unstarted_write_never_lands_and_paste_is_allowed()
    {
        var rig = new Rig();
        bool sawCancel = false;
        var uia = new AsyncInserter(async (_, ct) =>
        {
            try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { sawCancel = true; }
            return UiaInsertOutcome.Failed; // abandoned before any write: what UiaInsertRunner reports
        });
        var r = await rig.Build(uia, uiaProfile: true).InsertAsync(Req(), default);
        Assert.True(sawCancel);
        Assert.Equal([PasteChord.CtrlV], rig.Sent); // the inserter proved nothing was written, so the paste fallback is safe
        Assert.Equal(InsertionOutcome.Unconfirmed, r.Outcome);
    }

    [Fact]
    public async Task An_inserter_that_stays_silent_after_cancellation_is_treated_as_possibly_written_and_never_pasted()
    {
        var rig = new Rig { Grace = TimeSpan.FromMilliseconds(50) };
        var never = new TaskCompletionSource<UiaInsertOutcome>();
        var uia = new AsyncInserter((_, _) => never.Task);
        var r = await rig.Build(uia, uiaProfile: true).InsertAsync(Req(), default);
        Assert.Empty(rig.Sent);
        Assert.Equal(InsertionOutcome.Unconfirmed, r.Outcome);
        Assert.Equal(InsertionStrategy.UiaValue, r.Strategy);
        Assert.Equal("synthetic dictated words", rig.Native.Stored);
        never.SetResult(UiaInsertOutcome.Failed); // a late answer changes nothing and must not fault anything
    }

    [Fact]
    public void The_outer_bound_is_longer_than_the_inserters_own_single_bound()
    {
        // FlaUiaProbe.InsertTimeout is 2 s for slot wait plus run together; the outer net must not fire before it does.
        Assert.True(new InsertionSeams().UiaTimeout > TimeSpan.FromSeconds(2));
    }

    // ---- finding 4

    [Fact]
    public async Task Focus_moving_to_a_password_edit_after_the_clipboard_work_blocks_the_keystrokes()
    {
        var rig = new Rig { Control = _ => ("abc", true) };
        var r = await rig.Build().InsertAsync(Req(), default);
        Assert.Empty(rig.Sent);
        Assert.Equal(InsertionOutcome.Refused, r.Outcome);
        Assert.Equal(ReasonCode.TargetProtectedField, r.Reason);
    }

    [Fact]
    public async Task Focus_moving_to_another_control_of_the_same_window_holds_the_paste()
    {
        var rig = new Rig { Control = _ => ("def", false) };
        var r = await rig.Build(target: Target("abc")).InsertAsync(Req(Target("abc")), default);
        Assert.Empty(rig.Sent);
        Assert.Equal(InsertionOutcome.Held, r.Outcome);
        Assert.Equal(ReasonCode.TargetControlChanged, r.Reason);
        Assert.Equal("synthetic dictated words", rig.Native.Stored);
    }

    [Fact]
    public async Task The_same_control_still_pastes()
    {
        var rig = new Rig { Control = _ => ("abc", false) };
        var r = await rig.Build(target: Target("abc")).InsertAsync(Req(Target("abc")), default);
        Assert.Equal([PasteChord.CtrlV], rig.Sent);
        Assert.Equal(InsertionOutcome.Unconfirmed, r.Outcome);
    }

    // ---- finding 8

    static string Describe(Native.Input[] seq) => string.Join(" ", seq.Select(i => $"{i.Ki.Vk:X2}{((i.Ki.Flags & Native.KeyUp) != 0 ? "^" : "v")}{((i.Ki.Flags & Native.KeyExtended) != 0 ? "e" : "")}"));

    [Fact]
    public void A_chord_modifier_the_user_is_already_holding_gets_no_down_and_no_up_event()
    {
        Assert.Equal("56v 56^", Describe(KeyboardGuard.BuildInputs(PasteChord.CtrlV, vk => vk == Native.VkControl)));
        Assert.Equal("11v 56v 56^ 11^", Describe(KeyboardGuard.BuildInputs(PasteChord.CtrlShiftV, vk => vk == Native.VkShift)));
        Assert.Equal("56v 56^", Describe(KeyboardGuard.BuildInputs(PasteChord.CtrlShiftV, vk => vk is Native.VkShift or Native.VkControl)));
        Assert.Equal("2Dve 2D^e", Describe(KeyboardGuard.BuildInputs(PasteChord.ShiftInsert, vk => vk == Native.VkShift)));
    }

    [Fact]
    public void Nothing_held_builds_the_full_chord()
    {
        Assert.Equal("11v 56v 56^ 11^", Describe(KeyboardGuard.BuildInputs(PasteChord.CtrlV, _ => false)));
        Assert.Equal("11v 56v 56^ 11^", Describe(KeyboardGuard.BuildInputs(PasteChord.CtrlV)));
    }

    [Fact]
    public void A_held_modifier_never_appears_as_a_key_up_in_the_events()
    {
        foreach (var chord in new[] { PasteChord.CtrlV, PasteChord.CtrlShiftV, PasteChord.ShiftInsert })
            foreach (var held in KeyboardGuard.ChordModifiers(chord))
                Assert.DoesNotContain(KeyboardGuard.BuildInputs(chord, vk => vk == held), i => i.Ki.Vk == held);
    }

    [Fact]
    public void A_partial_injection_is_rolled_back_with_key_ups_for_exactly_the_keys_left_down()
    {
        var seq = KeyboardGuard.BuildInputs(PasteChord.CtrlShiftV); // 11v 10v 56v 56^ 10^ 11^
        Assert.Equal("10^ 11^", Describe(KeyboardGuard.Rollback(seq, 2)));        // both modifiers down, nothing else
        Assert.Equal("56^ 10^ 11^", Describe(KeyboardGuard.Rollback(seq, 3)));    // the key is down too
        Assert.Equal("10^ 11^", Describe(KeyboardGuard.Rollback(seq, 4)));        // the key already came back up
        Assert.Equal("", Describe(KeyboardGuard.Rollback(seq, 6)));               // complete: nothing to undo
        Assert.Equal("", Describe(KeyboardGuard.Rollback(seq, 0)));
        Assert.Equal("2D^e", Describe(KeyboardGuard.Rollback(KeyboardGuard.BuildInputs(PasteChord.ShiftInsert, vk => vk == Native.VkShift), 1))); // keeps the extended flag
    }
}
