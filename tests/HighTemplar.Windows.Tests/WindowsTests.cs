using HighTemplar.Engine;
using HighTemplar.Application;
using HighTemplar.Persistence;
using Microsoft.Extensions.DependencyInjection;
using HighTemplar.Windows;
using Xunit;

namespace HighTemplar.Windows.Tests;

public class FrameChunkerTests
{
    [Fact]
    public void Arbitrary_buffers_become_fixed_frames_without_losing_samples()
    {
        var c = new FrameChunker(4);
        var frames = new List<short[]>();
        frames.AddRange(c.Add([1, 2, 3]));
        Assert.Empty(frames);
        frames.AddRange(c.Add([4, 5, 6, 7, 8, 9]));
        Assert.Equal(2, frames.Count);
        Assert.Equal(new short[] { 1, 2, 3, 4 }, frames[0]);
        Assert.Equal(new short[] { 5, 6, 7, 8 }, frames[1]);
        frames.AddRange(c.Add([10, 11, 12]));
        Assert.Equal(new short[] { 9, 10, 11, 12 }, frames[2]);
    }
}

public class HoldKeyWatcherTests
{
    [Fact]
    public async Task Press_and_release_are_reported_once_each()
    {
        bool down = false; int pressed = 0, released = 0;
        using var w = new HoldKeyWatcher(0x41, vk => down && vk == 0x41, TimeSpan.FromMilliseconds(5));
        w.Pressed += () => Interlocked.Increment(ref pressed);
        w.Released += () => Interlocked.Increment(ref released);
        w.Start();
        await Task.Delay(40); down = true; await Task.Delay(60); down = false; await Task.Delay(60);
        Assert.Equal(1, pressed);
        Assert.Equal(1, released);
    }
}

public class ControlHeuristicsTests
{
    [Theory]
    [InlineData("Edit", 0x20L, true)]
    [InlineData("edit", 0x30L, true)]
    [InlineData("Edit", 0x10L, false)]
    [InlineData("Chrome_RenderWidgetHostHWND", 0x20L, false)]
    public void Password_edits_are_detected_by_class_and_style(string cls, long style, bool expected) =>
        Assert.Equal(expected, ControlHeuristics.IsPasswordEdit(cls, style));
}

public class UiaWiringTests
{
    sealed class FakeUia(UiaEvidence e) : IUiaProbe { public UiaEvidence ReadFocused() => e; }

    [Fact]
    public void Unknown_uia_evidence_is_never_treated_as_a_password_or_a_writable_field()
    {
        var unknown = new UiaEvidence(false, true, true, "");
        Assert.False(unknown is { Known: true, IsPassword: true });
        Assert.False(unknown is { Known: true, SupportsValueWrite: true });
        Assert.True(new UiaEvidence(true, true, false, "Edit") is { Known: true, IsPassword: true });
        Assert.NotNull(new FakeUia(unknown).ReadFocused());
    }
}

public class WindowsCompositionTests
{
    sealed class Plain : IBlobProtector
    {
        public byte[] Protect(byte[] data) => data;
        public byte[] Unprotect(byte[] data) => data;
    }

    [Fact]
    public void The_full_container_resolves_with_the_real_windows_services_and_the_view_models()
    {
        var root = Path.Combine(Path.GetTempPath(), "ht-win-" + Guid.NewGuid().ToString("N"));
        try
        {
            var services = new ServiceCollection();
            services.AddHighTemplarPersistence(root, new Plain());
            services.AddHighTemplarApplication(Path.Combine(root, "Offline"));
            services.AddHighTemplarWindows();
            using var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
            Assert.IsType<WaveInAudioSource>(sp.GetService(typeof(HighTemplar.Engine.IAudioSource)));
            Assert.IsType<WinInsertionService>(sp.GetService(typeof(HighTemplar.Engine.IInsertionService)));
            Assert.NotNull(sp.GetService(typeof(HighTemplar.Application.DictationService)));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}

public class HoldToTalkTests
{
    sealed class Recorder : IHoldDictation
    {
        public List<string> Calls = [];
        public Task HoldStartAsync() { lock (Calls) Calls.Add("start"); return Task.Delay(30); }
        public Task HoldStopAsync() { lock (Calls) Calls.Add("stop"); return Task.CompletedTask; }
    }

    [Fact]
    public async Task A_quick_tap_still_starts_before_it_stops_and_never_overlaps()
    {
        bool down = false; var rec = new Recorder();
        using var c = new HoldToTalkController(new HoldKeyWatcher(0x78, vk => down && vk == 0x78, TimeSpan.FromMilliseconds(5)), rec, () => true);
        c.Start();
        await Task.Delay(30); down = true; await Task.Delay(25); down = false;
        for (int i = 0; i < 100; i++) { await c.Idle(); lock (rec.Calls) if (rec.Calls.Count == 2) break; await Task.Delay(20); }
        Assert.Equal(["start", "stop"], rec.Calls);
    }

    [Fact]
    public async Task The_key_is_ignored_when_hold_style_is_not_selected()
    {
        bool down = false; var rec = new Recorder();
        using var c = new HoldToTalkController(new HoldKeyWatcher(0x78, vk => down && vk == 0x78, TimeSpan.FromMilliseconds(5)), rec, () => false);
        c.Start();
        await Task.Delay(30); down = true; await Task.Delay(40); down = false; await Task.Delay(40);
        await c.Idle();
        Assert.Empty(rec.Calls);
    }

    [Theory]
    [InlineData("F9", 0x78)]
    [InlineData("f1", 0x70)]
    [InlineData("pause", 0x13)]
    public void Shortcut_text_maps_to_a_virtual_key(string text, int vk)
    {
        Assert.True(KeyNames.TryParse(text, out int got));
        Assert.Equal(vk, got);
    }

    [Theory]
    [InlineData("")]
    [InlineData("F99")]
    [InlineData("Ctrl+Z")]
    [InlineData("A")] [InlineData("z")] [InlineData("7")] [InlineData("Space")] [InlineData(" space ")]
    [InlineData(";")] [InlineData(",")] [InlineData(".")] [InlineData("-")] [InlineData("/")] [InlineData("Enter")] [InlineData("Tab")] [InlineData("Backspace")]
    public void Unknown_shortcut_text_is_rejected(string text) => Assert.False(KeyNames.TryParse(text, out _));
}

public class UiaInsertionTests
{
    sealed class Targets(TargetInfo t) : ITargetService
    {
        public Task<TargetInfo> CaptureAsync(CancellationToken ct) => Task.FromResult(t);
        public Task<TargetInfo> ObserveAsync(TargetInfo c, CancellationToken ct) => Task.FromResult(t);
    }
    sealed class Inserter(UiaInsertOutcome o) : IUiaInserter
    {
        public int Calls; public UiaInsertOutcome TryInsertIntoEmptyField(string text) { Calls++; return o; }
    }

    static readonly AppProfile[] Profiles = [new("fancyapp", TargetClass.PlainEditor, AllowUiaValue: true)];
    static TargetInfo Target() => new() { WindowHandle = 5, ProcessId = 9, ProcessName = "fancyapp", SupportsUiaValue = true, Class = TargetClass.PlainEditor };

    [Fact]
    public async Task A_confirmed_uia_write_is_the_only_confirmed_insertion_and_skips_the_clipboard()
    {
        var u = new Inserter(UiaInsertOutcome.Confirmed);
        var svc = new WinInsertionService(new Targets(Target()), new ClipboardAccess(), Profiles, u, new InsertionSeams { Foreground = () => 5 });
        var r = await svc.InsertAsync(new(Target(), "hello", ClipboardPolicy.KeepDictatedText, Guid.NewGuid()), default);
        Assert.Equal(InsertionOutcome.Confirmed, r.Outcome);
        Assert.Equal(InsertionStrategy.UiaValue, r.Strategy);
        Assert.Equal(1, u.Calls);
    }

    [Fact]
    public async Task A_password_field_never_reaches_the_uia_writer()
    {
        var u = new Inserter(UiaInsertOutcome.Confirmed);
        var t = Target() with { IsProtectedField = true };
        var svc = new WinInsertionService(new Targets(t), new ClipboardAccess(), Profiles, u);
        var r = await svc.InsertAsync(new(t, "secret", ClipboardPolicy.KeepDictatedText, Guid.NewGuid()), default);
        Assert.Equal(InsertionOutcome.Refused, r.Outcome);
        Assert.Equal(0, u.Calls);
    }

    [Fact]
    public async Task Preserve_previous_policy_skips_clipboard_on_confirmed_uia_and_never_restores_on_unconfirmed_paste()
    {
        var u = new Inserter(UiaInsertOutcome.Confirmed);
        var svc = new WinInsertionService(new Targets(Target()), new ClipboardAccess(), Profiles, u, new InsertionSeams { Foreground = () => 5 });
        var confirmed = await svc.InsertAsync(new(Target(), "hello", ClipboardPolicy.PreservePreviousText, Guid.NewGuid()), default);
        Assert.Equal(InsertionOutcome.Confirmed, confirmed.Outcome);
        Assert.Equal(ReasonCode.None, confirmed.ClipboardReason);

        var unconfirmed = ClipboardPolicies.Decide(ClipboardPolicy.PreservePreviousText, false, InsertionOutcome.Unconfirmed);
        Assert.Equal(ClipboardAction.KeepDictated, unconfirmed.Action);
        Assert.Equal(ReasonCode.ClipboardRestoreSkippedUnconfirmed, unconfirmed.Reason);
    }
}

public class WindowClassTests
{
    [Theory]
    [InlineData("CASCADIA_HOSTING_WINDOW_CLASS", TargetClass.WindowsTerminal)]
    [InlineData("ConsoleWindowClass", TargetClass.LegacyTerminal)]
    [InlineData("SomethingElse", TargetClass.Unknown)]
    public void Window_class_classifies_unlisted_hosts(string cls, TargetClass expected) =>
        Assert.Equal(expected, ControlHeuristics.ClassifyWindow(cls));
}

public class TargetPickerTests
{
    static WindowCandidate W(int handle, int pid, string title = "Doc", string cls = "Notepad", bool visible = true, bool min = false, bool cloaked = false, bool tool = false) =>
        new(handle, pid, cls, title, visible, min, cloaked, tool);

    [Fact]
    public void The_app_behind_High_Templar_is_chosen_not_High_Templar_itself()
    {
        var picked = TargetPicker.PickPrevious([W(1, 100, "High Templar"), W(2, 100, "HUD"), W(3, 200, "Untitled - Notepad")], ownProcessId: 100);
        Assert.Equal(3, (int)picked!.Handle);
    }

    [Fact]
    public void Invisible_minimized_cloaked_tool_untitled_and_shell_windows_are_skipped()
    {
        var picked = TargetPicker.PickPrevious(
        [
            W(1, 200, visible: false), W(2, 200, min: true), W(3, 200, cloaked: true), W(4, 200, tool: true), W(5, 200, title: ""),
            W(6, 200, cls: "Shell_TrayWnd"), W(7, 300, "Real window", "Chrome_WidgetWin_1")
        ], 100);
        Assert.Equal(7, (int)picked!.Handle);
    }

    [Fact]
    public void Nothing_suitable_gives_null() =>
        Assert.Null(TargetPicker.PickPrevious([W(1, 100), W(2, 200, visible: false)], 100));
}
