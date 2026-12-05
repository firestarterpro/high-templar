using HighTemplar.Windows;
using Xunit;

namespace HighTemplar.Windows.Tests;

public class Pass2WinHoldKeyTests
{
    const int F9 = 0x78, Ctrl = 0x11, Alt = 0x12, Shift = 0x10, LWin = 0x5B;

    sealed class Keys
    {
        readonly HashSet<int> down = [];
        int samples;
        public void Down(params int[] k) { lock (down) foreach (var x in k) down.Add(x); }
        public void Up(params int[] k) { lock (down) foreach (var x in k) down.Remove(x); }
        public bool IsDown(int vk)
        {
            if (vk == F9) Interlocked.Increment(ref samples); // the watcher reads the hold key exactly once per poll tick
            lock (down) return down.Contains(vk);
        }

        /// <summary>
        /// Returns once the watcher has read the hold key three more times: the first read may belong to a tick that started before the
        /// change, the second is the tick that saw the change, and the third starts only after that tick has been fully processed.
        /// No sleeping, so a slow runner cannot make a state change invisible.
        /// </summary>
        public async Task Settle()
        {
            int target = Volatile.Read(ref samples) + 3;
            var limit = DateTime.UtcNow + TimeSpan.FromSeconds(20); // a cap so a dead watcher fails instead of hanging
            while (Volatile.Read(ref samples) < target)
            {
                Assert.True(DateTime.UtcNow < limit, "the watcher stopped polling");
                await Task.Delay(1);
            }
        }
    }

    sealed class Counter
    {
        public int Pressed, Released;
        public Counter(HoldKeyWatcher w) { w.Pressed += () => Interlocked.Increment(ref Pressed); w.Released += () => Interlocked.Increment(ref Released); }
    }

    /// <summary>A bare press and release, observed: proves the watcher is polling and reporting before a negative scenario is judged.</summary>
    static async Task ProveWatcherIsLive(Keys k, Counter c)
    {
        k.Down(F9); await k.Settle();
        Assert.Equal(1, c.Pressed);
        k.Up(F9); await k.Settle();
        Assert.Equal((1, 1), (c.Pressed, c.Released));
    }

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
        w.Start();
        await ProveWatcherIsLive(k, c);
        k.Down(modifier, F9); await k.Settle();
        k.Up(modifier); await k.Settle(); // releasing the modifier while F9 stays down must not start it either
        k.Up(F9); await k.Settle();
        Assert.Equal((1, 1), (c.Pressed, c.Released)); // unchanged since the proof: the modified press raised nothing
        await ProveWatcherIsLive2(k, c);               // and the watcher is still working afterwards
    }

    static async Task ProveWatcherIsLive2(Keys k, Counter c)
    {
        k.Down(F9); await k.Settle();
        k.Up(F9); await k.Settle();
        Assert.Equal((2, 2), (c.Pressed, c.Released));
    }

    [Fact]
    public async Task A_modifier_added_during_a_hold_ends_it_once_and_does_not_restart_it()
    {
        var k = new Keys();
        using var w = new HoldKeyWatcher(F9, k.IsDown, TimeSpan.FromMilliseconds(5));
        var c = new Counter(w);
        w.Start(); await k.Settle();
        k.Down(F9); await k.Settle();
        Assert.Equal(1, c.Pressed);
        k.Down(Ctrl); await k.Settle();
        k.Up(Ctrl); await k.Settle();
        k.Up(F9); await k.Settle();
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
        w.Start(); await k.Settle();
        Assert.Equal(0, c.Pressed);
        k.Up(F9); await k.Settle();
        Assert.Equal(0, c.Released); // there was no press to release
        k.Down(F9); await k.Settle();
        k.Up(F9); await k.Settle();
        Assert.Equal(1, c.Pressed);
        Assert.Equal(1, c.Released);
    }

    [Fact]
    public async Task A_bare_press_and_release_still_reports_once_each()
    {
        var k = new Keys();
        using var w = new HoldKeyWatcher(F9, k.IsDown, TimeSpan.FromMilliseconds(5));
        var c = new Counter(w);
        w.Start(); await k.Settle();
        k.Down(F9); await k.Settle(); k.Up(F9); await k.Settle();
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
        w.Start(); await k.Settle();
        k.Down(F9); await k.Settle(); k.Up(F9); await k.Settle();
        k.Down(F9); await k.Settle(); k.Up(F9); await k.Settle();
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
