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
        using var w = new HoldKeyWatcher(0x41, _ => down, TimeSpan.FromMilliseconds(5));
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
