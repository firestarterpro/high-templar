using HighTemplar.Windows;
using Xunit;

namespace HighTemplar.Windows.Tests;

public class Pass2bWatcherAndAudioTests
{
    const int F9 = 0x78;

    // ---- finding 13

    [Fact]
    public async Task Disposing_while_a_handler_is_running_ends_the_loop_quietly_and_raises_nothing_more()
    {
        using var inHandler = new ManualResetEventSlim(false);
        using var leaveHandler = new ManualResetEventSlim(false);
        bool f9Down = false;
        int released = 0;
        var w = new HoldKeyWatcher(F9, vk => vk == F9 && Volatile.Read(ref f9Down), TimeSpan.FromMilliseconds(5));
        w.Pressed += () => { inHandler.Set(); leaveHandler.Wait(10_000); };
        w.Released += () => Interlocked.Increment(ref released);
        w.Start();
        Volatile.Write(ref f9Down, true);
        Assert.True(inHandler.Wait(TimeSpan.FromSeconds(20)), "Pressed never ran");

        w.Dispose();               // lands while the loop body is inside Raise
        Volatile.Write(ref f9Down, false); // a Released would be due on the next tick if the loop were still running
        leaveHandler.Set();

        var loop = w.LoopTask!;
        Assert.Same(loop, await Task.WhenAny(loop, Task.Delay(TimeSpan.FromSeconds(20))));
        Assert.False(loop.IsFaulted, loop.Exception?.ToString());
        Assert.Equal(0, Volatile.Read(ref released)); // nothing is raised after Dispose
    }

    [Fact]
    public void Starting_after_dispose_does_not_throw_and_never_runs_a_loop()
    {
        var w = new HoldKeyWatcher(F9, _ => false, TimeSpan.FromMilliseconds(5));
        w.Dispose();
        w.Start();
        Assert.Null(w.LoopTask);
        w.Dispose(); // idempotent
    }

    // ---- finding 15

    [Fact]
    public void A_fallback_subscriber_that_throws_does_not_stop_the_others()
    {
        var src = new WaveInAudioSource();
        var heard = new List<string>();
        src.DeviceFallback += _ => throw new InvalidOperationException("host handler bug");
        src.DeviceFallback += t => heard.Add(t);
        src.NotifyFallback("default microphone in use");
        Assert.Equal(["default microphone in use"], heard);
    }

    [Fact]
    public void A_fallback_with_no_subscriber_is_a_no_op()
    {
        new WaveInAudioSource().NotifyFallback("x");
    }
}
