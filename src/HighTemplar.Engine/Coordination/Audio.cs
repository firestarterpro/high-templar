namespace HighTemplar.Engine;

/// <summary>PCM16 mono frame with a speech flag computed by the capture-side activity detector.</summary>
public sealed record AudioFrame(long StartMs, int DurationMs, bool IsSpeech, ReadOnlyMemory<byte> Pcm16, int NoiseFloor = 0)
{
    public long EndMs => StartMs + DurationMs;
}

public sealed record AudioCaptureOptions(string DeviceId, int SampleRate = 16000, int Sensitivity = 88);

public interface IAudioCapture : IAsyncDisposable
{
    int SampleRate { get; }
    /// <summary>Open one device for the whole session. Throw on device failure.</summary>
    Task StartAsync(AudioCaptureOptions options, CancellationToken ct);
    /// <summary>Frames in order; completes after StopAsync once buffered frames are drained. Must not drop frames while the consumer is busy.</summary>
    IAsyncEnumerable<AudioFrame> ReadFramesAsync(CancellationToken ct);
    Task StopAsync();
}

public static class Wav
{
    public static byte[] Encode(ReadOnlySpan<byte> pcm16, int sampleRate)
    {
        var result = new byte[44 + pcm16.Length];
        void I32(int at, int v) => BitConverter.TryWriteBytes(result.AsSpan(at), v);
        "RIFF"u8.CopyTo(result); I32(4, 36 + pcm16.Length);
        "WAVEfmt "u8.CopyTo(result.AsSpan(8)); I32(16, 16);
        BitConverter.TryWriteBytes(result.AsSpan(20), (short)1);
        BitConverter.TryWriteBytes(result.AsSpan(22), (short)1);
        I32(24, sampleRate); I32(28, sampleRate * 2);
        BitConverter.TryWriteBytes(result.AsSpan(32), (short)2);
        BitConverter.TryWriteBytes(result.AsSpan(34), (short)16);
        "data"u8.CopyTo(result.AsSpan(36)); I32(40, pcm16.Length);
        pcm16.CopyTo(result.AsSpan(44));
        return result;
    }
}
