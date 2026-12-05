using System.Runtime.InteropServices;
using HighTemplar.Engine;
using HighTemplar.Windows.Native;

namespace HighTemplar.Windows.Audio;

public sealed record AudioDeviceInfo(uint Id, string Name);

public static class AudioDevices
{
    /// <summary>Capture devices from WinMM. MME truncates names to 31 characters; the same API produced the prototype's saved names.</summary>
    public static IReadOnlyList<AudioDeviceInfo> List()
    {
        var list = new List<AudioDeviceInfo>();
        uint count = Win32.waveInGetNumDevs();
        for (uint i = 0; i < count; i++)
            if (Win32.waveInGetDevCapsW(i, out var caps, (uint)Marshal.SizeOf<Win32.WaveInCaps>()) == 0)
                list.Add(new AudioDeviceInfo(i, caps.Name));
        return list;
    }

    /// <summary>Empty name means the system default (wave mapper). Returns null when a named device is not present.</summary>
    public static uint? Resolve(string name, IReadOnlyList<AudioDeviceInfo> devices)
    {
        if (string.IsNullOrWhiteSpace(name)) return Win32.WAVE_MAPPER;
        var hit = devices.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));
        return hit?.Id;
    }
}

/// <summary>WinMM capture: one device per session, 100 ms mono 16-bit frames.</summary>
public sealed class WinMmAudioSource(IStartCue? cue = null) : IAudioSource
{
    static readonly int[] Rates = [16000, 48000, 44100];

    public Task<IAudioCapture> OpenAsync(string inputDevice, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var devices = AudioDevices.List();
        uint? id = AudioDevices.Resolve(inputDevice, devices);
        if (id is null) throw new AudioException(ReasonCode.AudioDeviceUnavailable, "The selected microphone is disconnected.");
        if (devices.Count == 0) throw new AudioException(ReasonCode.AudioDeviceUnavailable, "No microphone is available.");

        var capture = WinMmCapture.Open(id.Value, inputDevice);
        capture.Begin();
        cue?.Play();
        return Task.FromResult<IAudioCapture>(capture);
    }
}

internal sealed class WinMmCapture : IAudioCapture
{
    const int Buffers = 12;           // 1.2 s of slack for a busy consumer
    const int SilenceTimeoutMs = 2500; // no completed buffer for this long means the device is gone or stalled
    static readonly uint HeaderSize = (uint)Marshal.SizeOf<Win32.WaveHeader>();

    readonly nint device, data, headers;
    readonly uint deviceId;
    readonly string requestedName;
    readonly int frameBytes;
    int prepared, next;
    bool started, disposed, enumerated;

    public int SampleRate { get; }

    WinMmCapture(nint device, int rate, uint deviceId, string requestedName)
    {
        this.device = device;
        SampleRate = rate;
        this.deviceId = deviceId;
        this.requestedName = requestedName;
        frameBytes = rate / 10 * 2;
        data = Marshal.AllocHGlobal(frameBytes * Buffers);
        headers = Marshal.AllocHGlobal((int)HeaderSize * Buffers);
    }

    nint Header(int i) => headers + i * (int)HeaderSize;

    internal static WinMmCapture Open(uint id, string requestedName)
    {
        foreach (int rate in new[] { 16000, 48000, 44100 })
        {
            var fmt = new Win32.WaveFormat { Tag = 1, Channels = 1, SampleRate = rate, ByteRate = rate * 2, Block = 2, Bits = 16 };
            if (Win32.waveInOpen(out nint handle, id, ref fmt, 0, 0, 0) != 0) continue;
            var capture = new WinMmCapture(handle, rate, id, requestedName);
            try { capture.Prepare(); return capture; }
            catch { capture.Release(); throw; }
        }
        throw new AudioException(ReasonCode.AudioDeviceUnavailable, "Microphone unavailable. Check the default input and Windows microphone permissions.");
    }

    void Prepare()
    {
        for (int i = 0; i < Buffers; i++)
        {
            Marshal.StructureToPtr(new Win32.WaveHeader { Data = data + i * frameBytes, Length = frameBytes }, Header(i), false);
            Check(Win32.waveInPrepareHeader(device, Header(i), HeaderSize));
            prepared++;
            Check(Win32.waveInAddBuffer(device, Header(i), HeaderSize));
        }
    }

    internal void Begin()
    {
        if (started) return;
        Check(Win32.waveInStart(device));
        started = true;
    }

    public async IAsyncEnumerable<AudioFrame> FramesAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        if (enumerated) throw new InvalidOperationException("A capture supports a single frame stream.");
        enumerated = true;
        Begin();
        var stall = System.Diagnostics.Stopwatch.StartNew();
        while (!ct.IsCancellationRequested)
        {
            if (disposed) yield break;
            var h = Marshal.PtrToStructure<Win32.WaveHeader>(Header(next));
            if ((h.Flags & Win32.WHDR_DONE) != 0 && h.Recorded > 0)
            {
                int bytes = h.Recorded & ~1;
                var samples = new short[bytes / 2];
                Marshal.Copy(h.Data, samples, 0, samples.Length);
                Check(Win32.waveInAddBuffer(device, Header(next), HeaderSize)); // hand the buffer back before yielding
                next = (next + 1) % Buffers;
                stall.Restart();
                yield return new AudioFrame(samples, SampleRate);
                continue;
            }
            if (stall.ElapsedMilliseconds > SilenceTimeoutMs && !DeviceStillPresent())
                throw new AudioException(ReasonCode.AudioDeviceUnavailable, "The microphone stopped delivering audio.");
            try { await Task.Delay(15, ct); } catch (OperationCanceledException) { yield break; }
        }
    }

    bool DeviceStillPresent()
    {
        if (requestedName.Length == 0) return Win32.waveInGetNumDevs() > 0;
        return AudioDevices.List().Any(d => string.Equals(d.Name, requestedName, StringComparison.OrdinalIgnoreCase));
    }

    void Check(uint result)
    {
        if (result != 0) throw new AudioException(ReasonCode.AudioDeviceUnavailable, $"Windows microphone error ({result}).");
    }

    public ValueTask DisposeAsync()
    {
        Release();
        return ValueTask.CompletedTask;
    }

    void Release()
    {
        if (disposed) return;
        disposed = true;
        Win32.waveInReset(device);
        bool held = false;
        for (int i = 0; i < prepared; i++) held |= Win32.waveInUnprepareHeader(device, Header(i), HeaderSize) != 0;
        uint closed = Win32.waveInClose(device);
        // A driver that still owns the buffers must keep valid memory until process exit, as the prototype does.
        if (held || closed != 0) return;
        Marshal.FreeHGlobal(headers);
        Marshal.FreeHGlobal(data);
    }
}
