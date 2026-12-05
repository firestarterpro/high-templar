namespace HighTemplar.Engine;

public enum SegmentCause { Pause, Stop, HardLimitAtSilence, HardLimitForced }

public sealed record SpeechSegment(short[] Samples, int SampleRate, SegmentCause Cause, int Index)
{
    public int DurationMs => (int)((long)Samples.Length * 1000 / SampleRate);
}

public sealed record SegmenterStep(bool Voiced, SpeechSegment? Segment);

public sealed record SegmenterOptions
{
    public int StartupExclusionMs { get; init; } = 400;
    public int PauseMs { get; init; } = 1600;
    public int HardLimitMs { get; init; } = 45000;
    /// <summary>How far back from the hard limit a quiet frame may be chosen as the cut point.</summary>
    public int HardLimitSearchMs { get; init; } = 8000;
    /// <summary>If speech never pauses, the forced cut happens this long after the soft limit.</summary>
    public int HardLimitGraceMs { get; init; } = 10000;
    public int OverlapMs { get; init; } = 400;
    public int PreRollMs { get; init; } = 300;
    /// <summary>Trailing silence kept on a pause cut.</summary>
    public int TailMs { get; init; } = 300;
    public int Sensitivity { get; init; } = 88;
    /// <summary>False for hold-to-talk and manual tap: the take ends when the user stops it.</summary>
    public bool CutOnPause { get; init; } = true;

    /// <summary>Clamps taken from the prototype's settings handlers.</summary>
    public SegmenterOptions Normalized() => this with
    {
        PauseMs = Math.Clamp(PauseMs, 800, 10000),
        HardLimitMs = Math.Clamp(HardLimitMs, 10000, 55000),
        Sensitivity = Math.Clamp(Sensitivity, 0, 100)
    };
}

/// <summary>Port of the prototype's SpeechActivity: RMS threshold per sensitivity plus a rolling noise floor.</summary>
public sealed class VoiceDetector(int sensitivity = 88)
{
    double floor;
    public int NoiseFloor { get; private set; }
    public double Threshold => 260 - 1.7 * sensitivity;

    public bool Observe(double rms)
    {
        if (rms > Threshold) return true;
        floor = floor == 0 ? rms : floor * 0.96 + rms * 0.04;
        NoiseFloor = (int)floor;
        return false;
    }
}

/// <summary>
/// Pure, deterministic segmentation. Time is measured in audio frames, so no clock is involved.
/// Startup-sound frames are excluded; pauses end a segment; a segment past the hard limit is cut at the latest quiet frame
/// (carrying later frames into the next segment) and only cut inside speech after a grace period, with overlap.
/// </summary>
public sealed class SpeechSegmenter(SegmenterOptions options)
{
    sealed record Entry(AudioFrame Frame, double Rms, bool Voiced);

    readonly SegmenterOptions o = options.Normalized();
    readonly VoiceDetector detector = new(options.Normalized().Sensitivity);
    List<Entry> buffer = [];
    int elapsedMs, quietMs, voicedRun, index;
    bool heard;

    public int BufferedMs => buffer.Sum(e => e.Frame.DurationMs);

    public SegmenterStep Push(AudioFrame frame)
    {
        elapsedMs += frame.DurationMs;
        if (elapsedMs <= o.StartupExclusionMs) return new(false, null);

        double rms = frame.Rms();
        bool voiced = detector.Observe(rms);
        buffer.Add(new(frame, rms, voiced));
        if (voiced) { quietMs = 0; voicedRun++; heard |= voicedRun >= 2; }
        else { quietMs += frame.DurationMs; voicedRun = 0; }

        if (!heard)
        {
            int keep = (o.PreRollMs + frame.DurationMs - 1) / frame.DurationMs + 1;
            if (buffer.Count > keep) buffer.RemoveRange(0, buffer.Count - keep);
            return new(voiced, null);
        }

        int pause = Math.Clamp(Math.Max(o.PauseMs, 1200) + Math.Min(800, detector.NoiseFloor * 2), 1200, 10800);
        if (o.CutOnPause && quietMs >= pause)
            return new(voiced, Emit(buffer.Count, SegmentCause.Pause, 0));

        int duration = BufferedMs;
        if (duration >= o.HardLimitMs)
        {
            int searchFrames = Math.Max(1, o.HardLimitSearchMs / frame.DurationMs);
            for (int i = buffer.Count - 1; i >= Math.Max(0, buffer.Count - searchFrames); i--)
                if (!buffer[i].Voiced)
                    return new(voiced, Emit(i + 1, SegmentCause.HardLimitAtSilence, 0));
            if (duration >= o.HardLimitMs + o.HardLimitGraceMs)
            {
                int window = Math.Max(1, 2000 / frame.DurationMs), best = buffer.Count - 1;
                for (int i = buffer.Count - 1; i >= Math.Max(0, buffer.Count - window); i--)
                    if (buffer[i].Rms < buffer[best].Rms) best = i;
                return new(voiced, Emit(best + 1, SegmentCause.HardLimitForced, o.OverlapMs));
            }
        }
        return new(voiced, null);
    }

    /// <summary>End of session: emit whatever speech is buffered. Returns null when no speech was heard.</summary>
    public SpeechSegment? Flush()
    {
        var segment = heard ? Emit(buffer.Count, SegmentCause.Stop, 0) : null;
        buffer = []; heard = false; quietMs = 0; voicedRun = 0;
        return segment;
    }

    SpeechSegment Emit(int count, SegmentCause cause, int overlapMs)
    {
        var emitted = buffer.GetRange(0, count);
        var rest = buffer.GetRange(count, buffer.Count - count);
        // A pause cut ends in a long run of silence: keep only a short tail so providers are not sent seconds of nothing.
        if (cause == SegmentCause.Pause)
        {
            int lastVoiced = emitted.FindLastIndex(e => e.Voiced);
            if (lastVoiced >= 0)
            {
                int tailFrames = Math.Max(1, o.TailMs / emitted[lastVoiced].Frame.DurationMs), keep = Math.Min(emitted.Count, lastVoiced + 1 + tailFrames);
                emitted = emitted.GetRange(0, keep);
            }
        }
        // Next segment starts with pre-roll: quiet audio only (so no word is repeated), or a deliberate overlap for forced cuts.
        int carryMs = cause == SegmentCause.HardLimitForced ? overlapMs : o.PreRollMs;
        var carry = new List<Entry>();
        int taken = 0;
        for (int i = emitted.Count - 1; i >= 0 && taken < carryMs && (cause == SegmentCause.HardLimitForced || !emitted[i].Voiced); i--)
        { carry.Insert(0, emitted[i]); taken += emitted[i].Frame.DurationMs; }
        carry.AddRange(rest);
        buffer = carry;

        // Recompute state for the carried audio.
        quietMs = 0; voicedRun = 0; heard = false;
        foreach (var e in buffer)
        {
            if (e.Voiced) { quietMs = 0; voicedRun++; heard |= voicedRun >= 2; }
            else { quietMs += e.Frame.DurationMs; voicedRun = 0; }
        }
        // Pure pre-roll silence must not make the next segment "heard".
        if (cause != SegmentCause.HardLimitForced && rest.Count == 0) heard = false;

        int rate = emitted[0].Frame.SampleRate;
        var samples = new short[emitted.Sum(e => e.Frame.Samples.Length)];
        int at = 0;
        foreach (var e in emitted) { e.Frame.Samples.CopyTo(samples, at); at += e.Frame.Samples.Length; }
        return new SpeechSegment(samples, rate, cause, index++);
    }
}

/// <summary>Idle-stop tracking on an injectable clock: a session with no speech for <c>IdleStopMs</c> must end.</summary>
public sealed class IdleMonitor(IClock clock, int idleStopMs)
{
    readonly TimeSpan limit = TimeSpan.FromMilliseconds(Math.Clamp(idleStopMs, 15000, 120000));
    DateTimeOffset last = clock.UtcNow;
    public void NoteSpeech() => last = clock.UtcNow;
    public bool IsExpired => clock.UtcNow - last >= limit;
}
