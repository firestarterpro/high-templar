namespace HighTemplar.Windows.Audio;

/// <summary>PCM WAV helpers for the start cue: read the length and trim it to fit the engine's 400 ms startup exclusion window.</summary>
public static class WavCue
{
    public const int ExclusionWindowMs = 400;

    /// <summary>Parses a 16-bit PCM mono/stereo WAV. Returns false for anything else.</summary>
    public static bool TryRead(byte[] wav, out int sampleRate, out int channels, out int dataOffset, out int dataLength)
    {
        sampleRate = channels = dataOffset = dataLength = 0;
        if (wav.Length < 44 || !IsTag(wav, 0, "RIFF") || !IsTag(wav, 8, "WAVE")) return false;
        int pos = 12;
        bool fmt = false;
        while (pos + 8 <= wav.Length)
        {
            int size = BitConverter.ToInt32(wav, pos + 4);
            if (size < 0) return false;
            if (IsTag(wav, pos, "fmt ") && size >= 16 && pos + 8 + 16 <= wav.Length)
            {
                if (BitConverter.ToInt16(wav, pos + 8) != 1 || BitConverter.ToInt16(wav, pos + 22) != 16) return false;
                channels = BitConverter.ToInt16(wav, pos + 10);
                sampleRate = BitConverter.ToInt32(wav, pos + 12);
                fmt = channels > 0 && sampleRate > 0;
            }
            else if (IsTag(wav, pos, "data"))
            {
                dataOffset = pos + 8;
                dataLength = Math.Min(size, wav.Length - dataOffset);
                return fmt;
            }
            pos += 8 + size + (size & 1);
        }
        return false;
    }

    public static int DurationMs(byte[] wav) =>
        TryRead(wav, out int rate, out int ch, out _, out int len) ? (int)((long)len / (2 * ch) * 1000 / rate) : 0;

    /// <summary>
    /// Returns a WAV no longer than <paramref name="maxMs"/> with a linear fade over the last <paramref name="fadeMs"/>,
    /// so a trimmed cue ends without a click. A cue already short enough is returned unchanged.
    /// </summary>
    public static byte[] TrimWithFade(byte[] wav, int maxMs, int fadeMs = 40)
    {
        if (!TryRead(wav, out int rate, out int ch, out int offset, out int length)) return wav;
        int frameBytes = 2 * ch;
        int maxBytes = (int)((long)maxMs * rate / 1000) * frameBytes;
        if (length <= maxBytes) return wav;

        var result = new byte[44 + maxBytes];
        WriteHeader(result, rate, ch, maxBytes);
        Buffer.BlockCopy(wav, offset, result, 44, maxBytes);
        int fadeFrames = Math.Min(maxBytes / frameBytes, (int)((long)fadeMs * rate / 1000));
        int frames = maxBytes / frameBytes;
        for (int f = frames - fadeFrames; f < frames; f++)
        {
            double gain = (double)(frames - 1 - f) / Math.Max(1, fadeFrames);
            for (int c = 0; c < ch; c++)
            {
                int i = 44 + f * frameBytes + c * 2;
                short s = BitConverter.ToInt16(result, i);
                BitConverter.TryWriteBytes(new Span<byte>(result, i, 2), (short)(s * gain));
            }
        }
        return result;
    }

    static void WriteHeader(byte[] w, int rate, int ch, int dataBytes)
    {
        void Tag(int at, string t) { for (int i = 0; i < 4; i++) w[at + i] = (byte)t[i]; }
        Tag(0, "RIFF"); BitConverter.TryWriteBytes(new Span<byte>(w, 4, 4), 36 + dataBytes);
        Tag(8, "WAVE"); Tag(12, "fmt ");
        BitConverter.TryWriteBytes(new Span<byte>(w, 16, 4), 16);
        BitConverter.TryWriteBytes(new Span<byte>(w, 20, 2), (short)1);
        BitConverter.TryWriteBytes(new Span<byte>(w, 22, 2), (short)ch);
        BitConverter.TryWriteBytes(new Span<byte>(w, 24, 4), rate);
        BitConverter.TryWriteBytes(new Span<byte>(w, 28, 4), rate * ch * 2);
        BitConverter.TryWriteBytes(new Span<byte>(w, 32, 2), (short)(ch * 2));
        BitConverter.TryWriteBytes(new Span<byte>(w, 34, 2), (short)16);
        Tag(36, "data"); BitConverter.TryWriteBytes(new Span<byte>(w, 40, 4), dataBytes);
    }

    static bool IsTag(byte[] b, int at, string tag) =>
        at + 4 <= b.Length && b[at] == tag[0] && b[at + 1] == tag[1] && b[at + 2] == tag[2] && b[at + 3] == tag[3];
}
