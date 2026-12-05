namespace HighTemplar.Engine;

public static class Wav
{
    /// <summary>16-bit mono PCM WAV with a canonical 44-byte header.</summary>
    public static byte[] Encode(ReadOnlySpan<short> samples, int sampleRate)
    {
        int bytes = samples.Length * 2;
        byte[] wav = new byte[44 + bytes];
        "RIFF"u8.CopyTo(wav);
        BitConverter.TryWriteBytes(wav.AsSpan(4), 36 + bytes);
        "WAVEfmt "u8.CopyTo(wav.AsSpan(8));
        BitConverter.TryWriteBytes(wav.AsSpan(16), 16);
        BitConverter.TryWriteBytes(wav.AsSpan(20), (short)1);
        BitConverter.TryWriteBytes(wav.AsSpan(22), (short)1);
        BitConverter.TryWriteBytes(wav.AsSpan(24), sampleRate);
        BitConverter.TryWriteBytes(wav.AsSpan(28), sampleRate * 2);
        BitConverter.TryWriteBytes(wav.AsSpan(32), (short)2);
        BitConverter.TryWriteBytes(wav.AsSpan(34), (short)16);
        "data"u8.CopyTo(wav.AsSpan(36));
        BitConverter.TryWriteBytes(wav.AsSpan(40), bytes);
        for (int i = 0; i < samples.Length; i++) BitConverter.TryWriteBytes(wav.AsSpan(44 + 2 * i), samples[i]);
        return wav;
    }

    /// <summary>Reads the canonical 16-bit mono PCM WAV written by <see cref="Encode"/>.</summary>
    public static (short[] Samples, int SampleRate) ReadPcm16(byte[] wav)
    {
        if (wav.Length < 44) throw new ArgumentException("Not a WAV file.", nameof(wav));
        int n = (wav.Length - 44) / 2;
        var s = new short[n];
        for (int i = 0; i < n; i++) s[i] = BitConverter.ToInt16(wav, 44 + 2 * i);
        return (s, SampleRate(wav));
    }

    public static int SampleRate(byte[] wav) => BitConverter.ToInt32(wav, 24);

    /// <summary>Box-average downsample to 16 kHz, ported from the prototype's offline path. Returns the input when already 16 kHz.</summary>
    public static byte[] At16Khz(byte[] wav)
    {
        int rate = SampleRate(wav);
        if (rate == 16000) return wav;
        if (rate < 16000) throw new ArgumentException("Upsampling is not supported.", nameof(wav));
        int count = (wav.Length - 44) / 2;
        int length = (int)((long)count * 16000 / rate);
        var output = new short[length];
        for (int i = 0; i < length; i++)
        {
            int from = (int)((long)i * rate / 16000), to = Math.Min(count, (int)((long)(i + 1) * rate / 16000));
            if (to <= from) { output[i] = from < count ? BitConverter.ToInt16(wav, 44 + 2 * from) : (short)0; continue; }
            int total = 0;
            for (int j = from; j < to; j++) total += BitConverter.ToInt16(wav, 44 + 2 * j);
            output[i] = (short)(total / (to - from));
        }
        return Encode(output, 16000);
    }
}
