namespace HighTemplar.Engine;

/// <summary>Turns per-window speech probabilities into padded, merged speech spans. Shared by every probability-based detector.</summary>
public static class VadSpans
{
    public static IReadOnlyList<SpeechSpan> FromProbabilities(IReadOnlyList<float> probs, int windowMs, float threshold, int minSpeechMs,
        int minSilenceMs, int padMs, int totalMs)
    {
        var raw = new List<(int S, int E)>();
        int start = -1, lastVoiced = -1;
        for (int i = 0; i < probs.Count; i++)
        {
            int t = i * windowMs;
            if (probs[i] >= threshold) { if (start < 0) start = t; lastVoiced = t + windowMs; }
            else if (start >= 0 && t - lastVoiced >= minSilenceMs) { raw.Add((start, lastVoiced)); start = -1; }
        }
        if (start >= 0) raw.Add((start, lastVoiced));
        var spans = new List<SpeechSpan>();
        foreach (var (s, e) in raw)
        {
            if (e - s < minSpeechMs) continue;
            int a = Math.Max(0, s - padMs), b = Math.Min(totalMs, e + padMs);
            if (spans.Count > 0 && a <= spans[^1].EndMs) spans[^1] = spans[^1] with { EndMs = b };
            else spans.Add(new(a, b));
        }
        return spans;
    }

    /// <summary>The audio inside the spans, joined. Gives every provider the same cleaned recording.</summary>
    public static short[] Cut(ReadOnlySpan<short> samples, int sampleRate, IReadOnlyList<SpeechSpan> spans)
    {
        var o = new List<short>();
        foreach (var sp in spans)
        {
            int a = (int)((long)sp.StartMs * sampleRate / 1000), b = Math.Min(samples.Length, (int)((long)sp.EndMs * sampleRate / 1000));
            if (b > a) o.AddRange(samples[a..b].ToArray());
        }
        return o.ToArray();
    }
}

/// <summary>
/// Dependency-free detector: frame RMS against an adaptive noise floor. The always-available stage when no model is installed, and
/// the baseline the Silero comparison measures against.
/// </summary>
public sealed class EnergyVad(double sensitivity = 3.0, int frameMs = 30, int minSpeechMs = 150, int minSilenceMs = 300, int padMs = 80) : IVoiceActivityDetector
{
    public IReadOnlyList<SpeechSpan> Detect(ReadOnlyMemory<short> samples, int sampleRate)
    {
        int frame = Math.Max(1, sampleRate * frameMs / 1000);
        int n = samples.Length / frame;
        if (n == 0) return [];
        var rms = new double[n];
        var span = samples.Span;
        for (int f = 0; f < n; f++)
        {
            double e = 0;
            for (int i = 0; i < frame; i++) { double v = span[f * frame + i]; e += v * v; }
            rms[f] = Math.Sqrt(e / frame);
        }
        // Noise floor: the 20th percentile of frame energy, never below a small constant.
        double floor = Math.Max(30, rms.OrderBy(x => x).ElementAt((int)(n * 0.2)));
        double gate = floor * sensitivity;
        var probs = rms.Select(r => r >= gate ? 1f : 0f).ToArray();
        return VadSpans.FromProbabilities(probs, frameMs, 0.5f, minSpeechMs, minSilenceMs, padMs, (int)((long)samples.Length * 1000 / sampleRate));
    }
}

/// <summary>Capture → VAD → transcription helper: removes non-speech from a recording and returns WAV bytes for the provider.</summary>
public static class VadStage
{
    /// <summary>When nothing is detected the original recording is returned untouched (the provider decides), never silent data loss.</summary>
    public static byte[] Apply(IVoiceActivityDetector vad, byte[] wav)
    {
        var (samples, rate) = Wav.ReadPcm16(wav);
        var spans = vad.Detect(samples, rate);
        if (spans.Count == 0) return wav;
        return Wav.Encode(VadSpans.Cut(samples, rate, spans), rate);
    }
}
