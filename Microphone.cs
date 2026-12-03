using System.IO;
using System.Runtime.InteropServices;

namespace HighTemplar;

sealed class SpeechActivity
{
    int voiced;
    double floor;
    public bool Heard { get; private set; }
    public int QuietMs { get; private set; }
    public int LevelPercent { get; private set; }
    /// <summary>Rolling ambient RMS estimate, used to lengthen the pause hangover in noisy rooms.</summary>
    public int NoiseFloor { get; private set; }
    /// <summary>0–100. 88 keeps the calibrated threshold; higher picks up quieter speech.</summary>
    public int Sensitivity { get; set; } = 88;
    public void Observe(double rms)
    {
        // Keep the calibrated threshold at the default sensitivity, but let the
        // launch-console slider trade noise rejection for quiet-room pickup.
        double threshold = 260 - 1.7 * Sensitivity;
        LevelPercent = Math.Min(100, (int)(rms / 20 * (0.55 + Sensitivity / 110.0)));
        if (rms > threshold) { voiced++; QuietMs = 0; Heard |= voiced >= 2; }
        else
        {
            voiced = 0;
            QuietMs += 100;
            floor = floor == 0 ? rms : floor * 0.96 + rms * 0.04;
            NoiseFloor = (int)floor;
        }
    }
}
sealed class Microphone : IDisposable
{
    public const int Seconds = 60;
    readonly nint device, buffer, header;
    readonly int sampleRate;
    static readonly uint HeaderSize = (uint)Marshal.SizeOf<Header>();
    bool disposed;

    const int Frames = Seconds * 10;
    int prepared, consumed;
    int FrameBytes => sampleRate / 10 * 2;
    nint Frame(int index) => header + index * (int)HeaderSize;
    public SpeechActivity Activity { get; } = new();
    public bool Heard => Activity.Heard;
    public int QuietMs => Activity.QuietMs;
    public int LevelPercent => Activity.LevelPercent;
    public void Poll()
    {
        while (consumed < prepared)
        {
            var chunk = Marshal.PtrToStructure<Header>(Frame(consumed));
            if ((chunk.Flags & 1) == 0) break;
            consumed++;
            double energy = 0;
            for (int i = 0; i < chunk.Recorded; i += 2)
            {
                double sample = Marshal.ReadInt16(chunk.Data, i);
                energy += sample * sample;
            }
            double rms = Math.Sqrt(energy / Math.Max(1, chunk.Recorded / 2));
            Activity.Observe(rms);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Caps { public ushort Maker, Product; public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        public uint Formats; public ushort Channels, Reserved; }
    [DllImport("winmm.dll")] static extern uint waveInGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern uint waveInGetDevCapsW(nuint id, out Caps caps, uint size);
    public static Dictionary<uint,string> Devices()
    {
        var devices = new Dictionary<uint,string>();
        for (uint i = 0; i < waveInGetNumDevs(); i++)
            if (waveInGetDevCapsW(i, out var caps, (uint)Marshal.SizeOf<Caps>()) == 0) devices[i] = caps.Name;
        return devices;
    }

    public Microphone(string name = "")
    {
        uint id = uint.MaxValue;
        if (name.Length > 0)
        {
            var devices = Devices();
            if (!devices.ContainsValue(name)) throw new InvalidOperationException("Selected microphone is disconnected.");
            id = devices.First(x => x.Value == name).Key;
        }
        foreach (int rate in new[] { 16000, 48000, 44100 })
        {
            var format = new Format { Tag = 1, Channels = 1, SampleRate = rate, ByteRate = rate * 2, Block = 2, Bits = 16 };
            if (waveInOpen(out device, id, ref format, 0, 0, 0) == 0)
            {
                sampleRate = rate;
                break;
            }
        }
        if (sampleRate == 0) throw new InvalidOperationException("Microphone unavailable. Check the default input and Windows microphone permissions.");
        int capacity = Seconds * sampleRate * 2;
        buffer = Marshal.AllocHGlobal(capacity);
        header = Marshal.AllocHGlobal(Frames * (int)HeaderSize);

        try
        {
            for (int i = 0; i < Frames; i++)
            {
                Marshal.StructureToPtr(new Header { Data = buffer + i * FrameBytes, Length = FrameBytes }, Frame(i), false);
                Check(waveInPrepareHeader(device, Frame(i), HeaderSize));
                prepared++;
                Check(waveInAddBuffer(device, Frame(i), HeaderSize));
            }
            Check(waveInStart(device));
        }
        catch { Dispose(); throw; }
    }

    public byte[] Stop()
    {
        Check(waveInReset(device));
        int count = Enumerable.Range(0, prepared).Sum(i => Marshal.PtrToStructure<Header>(Frame(i)).Recorded & ~1);
        if (count < sampleRate / 2) throw new InvalidOperationException("Recording too short. Speak after starting dictation.");
        return Wave(count, sampleRate, buffer);
    }

    internal static byte[] Wave(int count, int rate, nint data)
    {
        byte[] wave = new byte[count + 44];
        using var stream = new MemoryStream(wave);
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(count + 36);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(count);
        Marshal.Copy(data, wave, 44, count);
        return wave;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        waveInReset(device);
        bool held = false;
        for (int i = 0; i < prepared; i++) held |= waveInUnprepareHeader(device, Frame(i), HeaderSize) != 0;
        uint closed = waveInClose(device);
        // A driver that still owns the buffer must retain valid pointers until process exit.
        if (held || closed != 0) return;
        Marshal.FreeHGlobal(header);
        Marshal.FreeHGlobal(buffer);
    }

    static void Check(uint result)
    {
        if (result != 0) throw new InvalidOperationException($"Windows microphone error ({result}).");
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct Format { public short Tag, Channels; public int SampleRate, ByteRate; public short Block, Bits, Extra; }
    [StructLayout(LayoutKind.Sequential)]
    struct Header
    {
        public nint Data;
        public int Length, Recorded;
        public nint User;
        public int Flags, Loops;
        public nint Next, Reserved;
    }
    [DllImport("winmm.dll")] static extern uint waveInOpen(out nint handle, uint deviceId, ref Format format, nint callback, nint instance, uint flags);
    [DllImport("winmm.dll")] static extern uint waveInPrepareHeader(nint handle, nint header, uint size);
    [DllImport("winmm.dll")] static extern uint waveInAddBuffer(nint handle, nint header, uint size);
    [DllImport("winmm.dll")] static extern uint waveInStart(nint handle);
    [DllImport("winmm.dll")] static extern uint waveInReset(nint handle);
    [DllImport("winmm.dll")] static extern uint waveInUnprepareHeader(nint handle, nint header, uint size);
    [DllImport("winmm.dll")] static extern uint waveInClose(nint handle);
}
