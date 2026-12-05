using HighTemplar.Windows;
using NAudio.Wave;
using Xunit;

namespace HighTemplar.Windows.Tests;

public class Pass2WinAudioTests
{
    static readonly string[] Devices = ["Realtek Audio", "USB Mic", "Headset Microphone (Logitech PRO X Wireless Gaming Headset)".Substring(0, 31)];

    [Fact]
    public void An_empty_request_is_the_default_device_and_counts_as_matched()
    {
        Assert.Equal(-1, WaveInAudioSource.ResolveDevice(Devices, "", out bool matched));
        Assert.True(matched);
        Assert.Equal(-1, WaveInAudioSource.ResolveDevice(Devices, "   ", out matched));
        Assert.True(matched);
    }

    [Fact]
    public void An_exact_name_beats_a_substring_match()
    {
        string[] names = ["USB Mic Pro", "USB Mic"];
        Assert.Equal(1, WaveInAudioSource.ResolveDevice(names, "usb mic", out bool matched));
        Assert.True(matched);
        Assert.Equal(0, WaveInAudioSource.ResolveDevice(names, "Pro", out matched));
    }

    [Fact]
    public void A_partial_name_matches_by_substring()
    {
        Assert.Equal(1, WaveInAudioSource.ResolveDevice(Devices, "usb", out bool matched));
        Assert.True(matched);
    }

    [Fact]
    public void A_stored_full_name_longer_than_winmm_reports_matches_its_31_character_truncation()
    {
        const string full = "Headset Microphone (Logitech PRO X Wireless Gaming Headset)";
        Assert.True(full.Length > 31);
        Assert.Equal(2, WaveInAudioSource.ResolveDevice(Devices, full, out bool matched));
        Assert.True(matched);
    }

    [Fact]
    public void A_device_that_is_not_there_is_reported_so_the_caller_can_say_the_default_is_used()
    {
        Assert.Equal(-1, WaveInAudioSource.ResolveDevice(Devices, "Studio Condenser", out bool matched));
        Assert.False(matched);
        Assert.Equal(-1, WaveInAudioSource.ResolveDevice([], "anything", out matched));
        Assert.False(matched);
    }

    [Fact]
    public void A_short_device_name_is_not_matched_by_an_unrelated_long_request()
    {
        string[] names = ["Mic"];
        WaveInAudioSource.ResolveDevice(names, "Microphone Array (Realtek High Definition Audio)", out bool matched);
        Assert.False(matched);
    }

    sealed class FakeWave(bool startThrows) : IWaveIn
    {
        public bool Disposed, Stopped;
        public WaveFormat WaveFormat { get; set; } = new(16000, 16, 1);
        public event EventHandler<WaveInEventArgs>? DataAvailable { add { } remove { } }
        public event EventHandler<StoppedEventArgs>? RecordingStopped { add { } remove { } }
        public void StartRecording() { if (startThrows) throw new InvalidOperationException("device busy"); }
        public void StopRecording() => Stopped = true;
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void The_wave_device_is_disposed_when_StartRecording_throws()
    {
        var wave = new FakeWave(startThrows: true);
        Assert.Throws<InvalidOperationException>(() => new WaveInAudioSource.Capture(() => wave));
        Assert.True(wave.Disposed);
    }

    [Fact]
    public async Task A_started_capture_stops_disposes_and_completes_its_frames_on_dispose()
    {
        var wave = new FakeWave(startThrows: false);
        var capture = new WaveInAudioSource.Capture(() => wave);
        await capture.DisposeAsync();
        Assert.True(wave.Stopped);
        Assert.True(wave.Disposed);
        var frames = new List<HighTemplar.Engine.AudioFrame>();
        await foreach (var f in capture.FramesAsync(default)) frames.Add(f); // completes instead of waiting forever
        Assert.Empty(frames);
    }
}
