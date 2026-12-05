namespace HighTemplar.Engine;

public sealed record SegmentationOptions(
    int PauseMs = 1600,
    int HardLimitMs = 45000,
    int IdleStopMs = 60000,
    /// <summary>Frames this long after capture start are treated as silence (start sound).</summary>
    int StartupExclusionMs = 1000,
    int OverlapMs = 300,
    int MinSpeechMs = 250,
    /// <summary>When the hard limit is reached, search this far back for a silent gap to cut at.</summary>
    int CutLookbackMs = 8000,
    /// <summary>If no silence is found, keep waiting this long past the limit before a forced cut.</summary>
    int CutGraceMs = 5000,
    int MinCutSilenceMs = 150);

/// <summary>One analysed audio frame. IsSpeech comes from the capture-side activity detector.</summary>
public readonly record struct FrameInfo(long StartMs, int DurationMs, bool IsSpeech)
{
    public long EndMs => StartMs + DurationMs;
}

public enum SegmentKind { None, Segment }
public sealed record SegmentResult(SegmentKind Kind, long StartMs = 0, long EndMs = 0, bool Forced = false, long NextStartMs = 0)
{
    public static SegmentResult Nothing { get; } = new(SegmentKind.None);
}

public sealed record CutDecision(long CutMs, bool Forced);

public static class Segmentation
{
    public static bool IsExcluded(long frameStartMs, long captureStartMs, SegmentationOptions o) =>
        frameStartMs - captureStartMs < o.StartupExclusionMs;

    /// <summary>Prototype formula: longer pauses in noisier rooms, clamped to 1.2 to 3 s.</summary>
    public static int AdaptivePauseMs(SegmentationOptions o, int noiseFloor) =>
        Math.Clamp(Math.Max(o.PauseMs, 1200) + Math.Min(800, noiseFloor * 2), 1200, 3000);

    /// <summary>
    /// Pick a cut point for a segment that reached the hard limit. Prefers the latest silent gap inside the
    /// lookback window (cut in the middle of the gap, never mid-word). Returns null while still waiting for a gap
    /// within the grace period; after the grace period a forced cut is returned.
    /// </summary>
    public static CutDecision? FindCut(IReadOnlyList<FrameInfo> frames, long segmentStartMs, SegmentationOptions o)
    {
        if (frames.Count == 0) return null;
        long now = frames[^1].EndMs;
        long limit = segmentStartMs + o.HardLimitMs;
        if (now < limit) return null;

        long windowStart = Math.Max(segmentStartMs, limit - o.CutLookbackMs);
        long? best = null;
        long runStart = -1;
        for (int i = 0; i <= frames.Count; i++)
        {
            bool silent = i < frames.Count && !frames[i].IsSpeech;
            if (silent && runStart < 0) runStart = frames[i].StartMs;
            if (!silent && runStart >= 0)
            {
                long runEnd = i < frames.Count ? frames[i].StartMs : frames[^1].EndMs;
                if (runEnd - runStart >= o.MinCutSilenceMs && runEnd > windowStart && runStart > segmentStartMs)
                    best = (runStart + runEnd) / 2;
                runStart = -1;
            }
        }
        if (best is { } cut) return new(Math.Max(cut, segmentStartMs + 1), false);
        return now >= limit + o.CutGraceMs ? new(now, true) : null;
    }
}

/// <summary>Deterministic incremental segmenter. Feed frames in order; it reports segment boundaries.</summary>
public sealed class Segmenter
{
    readonly SegmentationOptions _o;
    readonly bool _pauseStops;
    readonly List<FrameInfo> _frames = [];
    long _captureStart = -1;
    long _segStart;
    long _lastSpeechEnd = -1;
    int _speechMs;

    /// <param name="pauseStops">false for tap and hold-to-talk, where only the user ends a take (hard limit still applies).</param>
    public Segmenter(SegmentationOptions options, bool pauseStops) { _o = options; _pauseStops = pauseStops; }

    public bool HeardSpeech => _speechMs >= _o.MinSpeechMs;
    public long CurrentSegmentStartMs => _segStart;

    public SegmentResult Feed(FrameInfo raw, int noiseFloor = 0)
    {
        if (_captureStart < 0) { _captureStart = raw.StartMs; _segStart = raw.StartMs; }
        bool speech = raw.IsSpeech && !Segmentation.IsExcluded(raw.StartMs, _captureStart, _o);
        var f = raw with { IsSpeech = speech };
        _frames.Add(f);
        if (speech) { _speechMs += f.DurationMs; _lastSpeechEnd = f.EndMs; }

        if (!HeardSpeech)
        {
            // Only silence so far: keep a rolling pre-roll so the first word is never clipped.
            long keepFrom = f.EndMs - _o.OverlapMs;
            _frames.RemoveAll(x => x.EndMs <= keepFrom);
            _segStart = _frames.Count > 0 ? _frames[0].StartMs : f.StartMs;
            return SegmentResult.Nothing;
        }

        if (_pauseStops && _lastSpeechEnd >= 0 && f.EndMs - _lastSpeechEnd >= Segmentation.AdaptivePauseMs(_o with { PauseMs = _o.PauseMs }, noiseFloor))
            return Emit(f.EndMs, forced: false, overlap: false);

        var cut = Segmentation.FindCut(_frames, _segStart, _o);
        if (cut is not null) return Emit(cut.CutMs, cut.Forced, overlap: true);
        return SegmentResult.Nothing;
    }

    /// <summary>Called when the user stops: returns the pending segment if speech was heard.</summary>
    public SegmentResult Flush()
    {
        if (!HeardSpeech || _frames.Count == 0) return SegmentResult.Nothing;
        return new(SegmentKind.Segment, _segStart, _frames[^1].EndMs, false, _frames[^1].EndMs);
    }

    SegmentResult Emit(long endMs, bool forced, bool overlap)
    {
        var result = new SegmentResult(SegmentKind.Segment, _segStart, endMs, forced,
            overlap ? Math.Max(endMs - _o.OverlapMs, _segStart) : endMs);
        long next = result.NextStartMs;
        _frames.RemoveAll(x => x.EndMs <= next);
        _segStart = next;
        _speechMs = 0;
        _lastSpeechEnd = -1;
        foreach (var x in _frames.Where(x => x.IsSpeech)) { _speechMs += x.DurationMs; _lastSpeechEnd = x.EndMs; }
        return result;
    }
}

/// <summary>Idle stop for hands-free sessions, driven by an injectable clock.</summary>
public sealed class IdleMonitor(IClock clock, int idleMs)
{
    long _last = clock.NowMs;
    public void NoteActivity() => _last = clock.NowMs;
    public bool IsIdle => clock.NowMs - _last >= idleMs;
}
