using System.Runtime.CompilerServices;
using System.Threading.Channels;
using HighTemplar.Engine;
using NAudio.Wave;

namespace HighTemplar.Windows;

/// <summary>WinMM capture at 16 kHz mono 16-bit, chunked into 100 ms <see cref="AudioFrame"/>s. One device per session.</summary>
public sealed class WaveInAudioSource : IAudioSource
{
    public const int Rate = 16000;
    public Task<IAudioCapture> OpenAsync(string inputDevice, CancellationToken ct)
    {
        int device = -1;
        if (inputDevice.Length > 0)
            for (int i = 0; i < WaveInEvent.DeviceCount; i++)
                if (WaveInEvent.GetCapabilities(i).ProductName.Contains(inputDevice, StringComparison.OrdinalIgnoreCase)) { device = i; break; }
        if (WaveInEvent.DeviceCount == 0) throw new AudioException(ReasonCode.AudioDeviceUnavailable, "No input device.");
        return Task.FromResult<IAudioCapture>(new Capture(device));
    }

    sealed class Capture : IAudioCapture
    {
        readonly WaveInEvent wave;
        readonly Channel<AudioFrame> frames = Channel.CreateUnbounded<AudioFrame>();
        readonly FrameChunker chunker = new(Rate / 10);
        public int SampleRate => Rate;

        public Capture(int device)
        {
            wave = new WaveInEvent { DeviceNumber = device, WaveFormat = new WaveFormat(Rate, 16, 1), BufferMilliseconds = 50 };
            wave.DataAvailable += (_, e) =>
            {
                var s = new short[e.BytesRecorded / 2];
                Buffer.BlockCopy(e.Buffer, 0, s, 0, e.BytesRecorded);
                foreach (var f in chunker.Add(s)) frames.Writer.TryWrite(new AudioFrame(f, Rate));
            };
            wave.RecordingStopped += (_, e) => frames.Writer.TryComplete(e.Exception is null ? null :
                new AudioException(ReasonCode.AudioDeviceUnavailable, "Input device lost.", e.Exception));
            wave.StartRecording();
        }

        public async IAsyncEnumerable<AudioFrame> FramesAsync([EnumeratorCancellation] CancellationToken ct)
        {
            await foreach (var f in frames.Reader.ReadAllAsync(ct)) yield return f;
        }

        public ValueTask DisposeAsync() { try { wave.StopRecording(); } catch { } wave.Dispose(); return ValueTask.CompletedTask; }
    }
}

/// <summary>Pure re-chunker: arbitrary-size buffers in, fixed-size frames out. Unit tested.</summary>
public sealed class FrameChunker(int frameSamples)
{
    readonly List<short> pending = [];
    public IEnumerable<short[]> Add(short[] samples)
    {
        pending.AddRange(samples);
        while (pending.Count >= frameSamples)
        {
            yield return pending.GetRange(0, frameSamples).ToArray();
            pending.RemoveRange(0, frameSamples);
        }
    }
}
