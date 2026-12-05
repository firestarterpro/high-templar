using HighTemplar.Windows;
using Xunit;

namespace HighTemplar.Windows.Tests;

public class Pass2WinHoldKeyTests
{
    const int F9 = 0x78, Ctrl = 0x11, Alt = 0x12, Shift = 0x10, LWin = 0x5B;

    sealed class Keys
    {
        readonly HashSet<int> down = [];
        public void Down(params int[] k) { lock (down) foreach (var x in k) down.Add(x); }
        public void Up(params int[] k) { lock (down) foreach (var x in k) down.Remove(x); }
        public bool IsDown(int vk) { lock (down) return down.Contains(vk); }
    }

    sealed class Counter
    {
        public int Pressed, Released;
        public Counter(HoldKeyWatcher w) { w.Pressed += () => Interlocked.Increment(ref Pressed); w.Released += () => Interlocked.Increment(ref Released); }
    }

    static Task Tick() => Task.Delay(60);

    [Theory]
    [InlineData(Ctrl)]
    [InlineData(Alt)]
    [InlineData(Shift)]
    [InlineData(LWin)]
    public async Task The_hold_key_pressed_with_a_modifier_never_starts_dictation(int modifier)
    {
        var k = new Keys();
        using var w = new HoldKeyWatcher(F9, k.IsDown, TimeSpan.FromMilliseconds(5));
        var c = new Counter(w);
        w.Start(); await Tick();
        k.Down(modifier, F9); await Tick();
        k.Up(modifier); await Tick(); // releasing the modifier while F9 stays down must not start it either
        k.Up(F9); await Tick();
        Assert.Equal(0, c.Pressed);
        Assert.Equal(0, c.Released);
    }

    [Fact]
    public async Task A_modifier_added_during_a_hold_ends_it_once_and_does_not_restart_it()
    {
        var k = new Keys();
        using var w = new HoldKeyWatcher(F9, k.IsDown, TimeSpan.FromMilliseconds(5));
        var c = new Counter(w);
        w.Start(); await Tick();
        k.Down(F9); await Tick();
        Assert.Equal(1, c.Pressed);
        k.Down(Ctrl); await Tick();
        k.Up(Ctrl); await Tick();
        k.Up(F9); await Tick();
        Assert.Equal(1, c.Pressed);
        Assert.Equal(1, c.Released);
    }

    [Fact]
    public async Task A_key_already_held_when_watching_starts_is_ignored_until_it_is_released()
    {
        var k = new Keys();
        k.Down(F9);
        using var w = new HoldKeyWatcher(F9, k.IsDown, TimeSpan.FromMilliseconds(5));
        var c = new Counter(w);
        w.Start(); await Tick();
        Assert.Equal(0, c.Pressed);
        k.Up(F9); await Tick();
        Assert.Equal(0, c.Released); // there was no press to release
        k.Down(F9); await Tick();
        k.Up(F9); await Tick();
        Assert.Equal(1, c.Pressed);
        Assert.Equal(1, c.Released);
    }

    [Fact]
    public async Task A_bare_press_and_release_still_reports_once_each()
    {
        var k = new Keys();
        using var w = new HoldKeyWatcher(F9, k.IsDown, TimeSpan.FromMilliseconds(5));
        var c = new Counter(w);
        w.Start(); await Tick();
        k.Down(F9); await Tick(); k.Up(F9); await Tick();
        Assert.Equal((1, 1), (c.Pressed, c.Released));
    }

    [Fact]
    public async Task A_subscriber_that_throws_does_not_end_the_watch()
    {
        var k = new Keys();
        using var w = new HoldKeyWatcher(F9, k.IsDown, TimeSpan.FromMilliseconds(5));
        int released = 0;
        w.Pressed += () => throw new InvalidOperationException();
        w.Released += () => Interlocked.Increment(ref released);
        w.Start(); await Tick();
        k.Down(F9); await Tick(); k.Up(F9); await Tick();
        k.Down(F9); await Tick(); k.Up(F9); await Tick();
        Assert.Equal(2, released);
    }

    [Theory]
    [InlineData("Ctrl")]
    [InlineData("shift")]
    [InlineData("Alt")]
    [InlineData("Win")]
    [InlineData("Control")]
    public void Modifier_names_are_not_hold_keys(string text) => Assert.False(KeyNames.TryParse(text, out _));

    [Theory]
    [InlineData(0x10, true)] [InlineData(0x11, true)] [InlineData(0x12, true)] [InlineData(0x5B, true)] [InlineData(0x5C, true)]
    [InlineData(0xA0, true)] [InlineData(0xA5, true)] [InlineData(0x78, false)] [InlineData(0x13, false)] [InlineData(0x41, false)]
    public void Modifier_virtual_keys_are_recognised(int vk, bool expected) => Assert.Equal(expected, HoldKeyWatcher.IsModifierKey(vk));

    [Theory]
    [InlineData("F9")] [InlineData("Pause")] [InlineData("ScrollLock")]
    public void Ordinary_hold_keys_still_parse(string text) => Assert.True(KeyNames.TryParse(text, out int vk) && !HoldKeyWatcher.IsModifierKey(vk));
}
