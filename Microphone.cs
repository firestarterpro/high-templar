using System.IO;
using System.Runtime.InteropServices;

namespace HighTemplar;

sealed class Microphone : IDisposable
{
    public const int Seconds = 60;
    readonly nint device, buffer, header;
    readonly int sampleRate;
    static readonly uint HeaderSize = (uint)Marshal.SizeOf<Header>();
    bool disposed;

    public Microphone()
    {
        foreach (int rate in new[] { 16000, 48000, 44100 })
        {
            var format = new Format { Tag = 1, Channels = 1, SampleRate = rate, ByteRate = rate * 2, Block = 2, Bits = 16 };
            if (waveInOpen(out device, uint.MaxValue, ref format, 0, 0, 0) == 0)
            {
                sampleRate = rate;
                break;
            }
        }
        if (sampleRate == 0) throw new InvalidOperationException("Microphone unavailable. Check the default input and Windows microphone permissions.");
        int capacity = Seconds * sampleRate * 2;
        buffer = Marshal.AllocHGlobal(capacity);
        header = Marshal.AllocHGlobal((int)HeaderSize);
        Marshal.StructureToPtr(new Header { Data = buffer, Length = capacity }, header, false);
        try
        {
            Check(waveInPrepareHeader(device, header, HeaderSize));
            Check(waveInAddBuffer(device, header, HeaderSize));
            Check(waveInStart(device));
        }
        catch { Dispose(); throw; }
    }

    public byte[] Stop()
    {
        Check(waveInReset(device));
        int count = Marshal.PtrToStructure<Header>(header).Recorded & ~1;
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
        uint unprepared = waveInUnprepareHeader(device, header, HeaderSize);
        uint closed = waveInClose(device);
        // A driver that still owns the buffer must retain valid pointers until process exit.
        if (unprepared == 33 || closed != 0) return;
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
