using System.Runtime.CompilerServices;
using System.Threading.Channels;
using HighTemplar.Engine;
using NAudio.Wave;

namespace HighTemplar.Windows;

/// <summary>WinMM capture at 16 kHz mono 16-bit, chunked into 100 ms <see cref="AudioFrame"/>s. One device per session.</summary>
public sealed class WaveInAudioSource : IAudioSource
{
    public const int Rate = 16000;
    /// <summary>WinMM reports product names truncated to 31 characters (MAXPNAMELEN is 32 including the terminator).</summary>
    internal const int WinMmNameLength = 31;

    /// <summary>
    /// Raised (on the opening thread) when the configured microphone could not be found and the system default is used instead.
    /// There is no device picker in Settings yet, so this is a visible fallback and not a failure; the host may show the text.
    /// </summary>
    public event Action<string>? DeviceFallback;
    /// <summary>The text of the last fallback notice, or null when the last open used the device that was asked for.</summary>
    public string? LastDeviceNotice { get; private set; }

    public Task<IAudioCapture> OpenAsync(string inputDevice, CancellationToken ct)
    {
        int count = WaveInEvent.DeviceCount;
        if (count == 0) throw new AudioException(ReasonCode.AudioDeviceUnavailable, "No input device.");
        var names = new List<string>(count);
        for (int i = 0; i < count; i++) names.Add(WaveInEvent.GetCapabilities(i).ProductName);
        int device = ResolveDevice(names, inputDevice, out bool matched);
        LastDeviceNotice = null;
        if (!matched)
        {
            LastDeviceNotice = $"Microphone \"{inputDevice}\" was not found, so the default microphone is being used.";
            NotifyFallback(LastDeviceNotice);
        }
        return Task.FromResult<IAudioCapture>(new Capture(() => new WaveInEvent { DeviceNumber = device, WaveFormat = new WaveFormat(Rate, 16, 1), BufferMilliseconds = 50 }));
    }

    /// <summary>A notice is advisory: a subscriber that throws must not stop dictation or keep the other subscribers from hearing it.</summary>
    internal void NotifyFallback(string notice)
    {
        var handlers = DeviceFallback;
        if (handlers is null) return;
        foreach (var h in handlers.GetInvocationList().Cast<Action<string>>())
        {
            try { h(notice); } catch (Exception) { }
        }
    }

    /// <summary>
    /// Maps the configured device name to a WinMM device number: exact match first, then a substring match, then a match on the
    /// first 31 characters (WinMM truncates product names, so a stored full name never equals the reported one). An empty request
    /// is the default device (-1, matched). Nothing found is -1 with <paramref name="matched"/> false so the caller can say so.
    /// </summary>
    internal static int ResolveDevice(IReadOnlyList<string> names, string requested, out bool matched)
    {
        requested = (requested ?? "").Trim();
        if (requested.Length == 0) { matched = true; return -1; }
        matched = true;
        for (int i = 0; i < names.Count; i++) if (names[i].Equals(requested, StringComparison.OrdinalIgnoreCase)) return i;
        for (int i = 0; i < names.Count; i++) if (names[i].Contains(requested, StringComparison.OrdinalIgnoreCase)) return i;
        if (requested.Length > WinMmNameLength)
        {
            var prefix = requested[..WinMmNameLength];
            for (int i = 0; i < names.Count; i++) if (names[i].Length > 0 && names[i].Equals(prefix, StringComparison.OrdinalIgnoreCase)) return i;
        }
        matched = false;
        return -1;
    }

    internal sealed class Capture : IAudioCapture
    {
        readonly IWaveIn wave;
        readonly Channel<AudioFrame> frames = Channel.CreateUnbounded<AudioFrame>();
        readonly FrameChunker chunker = new(Rate / 10);
        public int SampleRate => Rate;

        public Capture(Func<IWaveIn> createWave)
        {
            wave = createWave();
            try
            {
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
            catch (Exception)
            {
                // The constructor never completes, so DisposeAsync would never run: release the native handle and buffers here.
                try { wave.Dispose(); } catch (Exception) { }
                throw;
            }
        }

        public async IAsyncEnumerable<AudioFrame> FramesAsync([EnumeratorCancellation] CancellationToken ct)
        {
            await foreach (var f in frames.Reader.ReadAllAsync(ct)) yield return f;
        }

        public ValueTask DisposeAsync()
        {
            try { wave.StopRecording(); } catch (Exception) { }
            try { wave.Dispose(); } catch (Exception) { }
            frames.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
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
