using System.Security.Cryptography;
using System.Text;

namespace HighTemplar.Engine;

/// <summary>Identifies one exact text version. <c>Version</c> changes whenever the text changes.</summary>
public readonly record struct TextRef(Guid TranscriptId, string Field, string Version)
{
    public const string Raw = "raw", Transformed = "transformed";
    public static string VersionOf(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..8].ToLowerInvariant();
    public static TextRef For(Guid id, string field, string text) => new(id, field, VersionOf(text));
}

/// <summary>
/// Issues the ref a control surface sees for a PROTECTED text (a take dictated into a password or other protected field). Nothing it
/// returns is derived from the words: the version token comes from the take id and a monotonic counter, and the counter moves only when
/// the text differs from the one seen before, so stale-selection checks still work. The text is compared to a private in-memory witness
/// to notice a change; the witness is never published, logged or persisted. The chunk id is derived from the published version, so it
/// is just as meaningless outside this process.
/// </summary>
public sealed class ProtectedRefIssuer
{
    const int Remembered = 16;
    readonly object gate = new();
    readonly Dictionary<(Guid Id, string Field), (string Witness, long Serial)> seen = [];
    long counter;

    public TextRef Issue(Guid id, string field, string text)
    {
        string witness = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        long serial;
        lock (gate)
        {
            if (!seen.TryGetValue((id, field), out var known) || known.Witness != witness)
            {
                if (seen.Count >= Remembered) seen.Clear(); // forgetting only costs one extra republish
                known = (witness, ++counter);
                seen[(id, field)] = known;
            }
            serial = known.Serial;
        }
        return new(id, field, Hex($"v|{id:N}|{serial}"));
    }

    /// <summary>The single chunk id of a protected text's masked page, derived from its published version.</summary>
    public static string ChunkId(TextRef published) => "c" + Hex($"c|{published.TranscriptId:N}|{published.Version}");

    static string Hex(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..8].ToLowerInvariant();
}

/// <summary>What the surface can draw, from its <c>hello</c>.</summary>
public sealed record SurfaceMetrics(int Rows, int Cols, int MaxCharsPerTile, int MaxLines)
{
    public int PageSize => Math.Max(1, Rows * Cols);
    public static readonly SurfaceMetrics Default = new(3, 3, 34, 3);
}

/// <summary>A span of the text. <c>Start</c> and <c>Length</c> are UTF-16 offsets into that exact version, for display and diagnostics only.</summary>
public sealed record Chunk(string Id, int Index, int Start, int Length, string Text, bool Truncated, bool ContinuesFromPrevious, bool ContinuesToNext);

/// <summary>
/// Cuts text into display chunks. Deterministic for a given text version and metrics; chunks are an ordered, gap-free, non-overlapping
/// cover. Boundaries prefer sentence ends, then clause marks, then spaces. A literal longer than a tile (path, URL) gets its own chunk
/// and is never split. The rules are an engine detail and may change without a protocol change.
/// </summary>
public static class StormChunker
{
    public static IReadOnlyList<Chunk> Chunk(string text, string version, SurfaceMetrics m)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        int cap = Math.Max(8, m.MaxCharsPerTile);
        var bounds = new List<(int Start, int End, bool Cut)>();
        int pos = 0;
        while (pos < text.Length)
        {
            int end = NextEnd(text, pos, cap, out bool cut);
            bounds.Add((pos, end, cut));
            pos = end;
        }
        // Whitespace-only runs fold into the previous chunk so the cover stays gap free.
        var merged = new List<(int Start, int End, bool Cut)>();
        foreach (var b in bounds)
        {
            if (string.IsNullOrWhiteSpace(text[b.Start..b.End]) && merged.Count > 0) merged[^1] = (merged[^1].Start, b.End, merged[^1].Cut);
            else merged.Add(b);
        }
        var chunks = new List<Chunk>(merged.Count);
        for (int i = 0; i < merged.Count; i++)
        {
            var (s, e, cut) = merged[i];
            string display = Flatten(text[s..e]);
            bool truncated = display.Length > cap;
            if (truncated)
            {
                int keep = cap - 1;
                if (keep > 0 && char.IsHighSurrogate(display[keep - 1])) keep--; // never cut a surrogate pair in half
                display = display[..keep] + "…";
            }
            bool fromPrev = i > 0 && merged[i - 1].Cut;
            string id = "c" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{version}|{i}|{s}|{e}")))[..8].ToLowerInvariant();
            chunks.Add(new(id, i, s, e - s, display, truncated, fromPrev, cut));
        }
        return chunks;
    }

    /// <summary>Tile text has no line breaks: the surface wraps within <c>maxLines</c> itself, so runs of whitespace (including newlines) become one space.</summary>
    static string Flatten(string s)
    {
        var sb = new StringBuilder(s.Length);
        bool space = false;
        foreach (char c in s.Trim())
        {
            if (char.IsWhiteSpace(c)) { space = true; continue; }
            if (space) { sb.Append(' '); space = false; }
            sb.Append(c);
        }
        return sb.ToString();
    }

    static int NextEnd(string t, int start, int cap, out bool cut)
    {
        cut = false;
        int len = t.Length;
        while (start < len && char.IsWhiteSpace(t[start])) start++;
        if (start >= len) return len;
        int limit = Math.Min(len, start + cap);
        // Greedy: include whole sentences while they fit.
        int lastSentence = -1;
        for (int i = start; i < limit; i++)
        {
            char c = t[i];
            bool end = c == '\n' || (c is '.' or '!' or '?') && (i + 1 >= len || char.IsWhiteSpace(t[i + 1])); // not "3.5" or "a.b"
            if (end) lastSentence = i + 1;
        }
        if (len <= start + cap) return TrimTail(t, len);              // the rest fits
        if (lastSentence > start) return TrimTail(t, lastSentence);
        // No sentence end in range: clause mark, then a space.
        int clause = -1, space = -1;
        for (int i = start; i < limit; i++)
        {
            if (t[i] is ',' or ';' or ':' && i + 1 < len && char.IsWhiteSpace(t[i + 1])) clause = i + 1;
            if (char.IsWhiteSpace(t[i]) && i > start) space = i;
        }
        int at = clause > start + cap / 3 ? clause : space > start ? space : -1;
        if (at < 0)
        {
            // One literal longer than a tile: keep it whole.
            int i = limit;
            while (i < len && !char.IsWhiteSpace(t[i])) i++;
            return TrimTail(t, i);
        }
        cut = true;
        return TrimTail(t, at);
    }

    static int TrimTail(string t, int end)
    {
        while (end < t.Length && char.IsWhiteSpace(t[end]) && t[end] != '\n') end++;
        return end;
    }
}

public sealed record LensCell(int R, int C, string ChunkId, int Index, string Text, bool Truncated, string Role, bool ContinuesFromPrevious, bool ContinuesToNext);

public sealed record LensPage(TextRef TextRef, string Layout, int Rows, int Cols, int PageIndex, int PageCount, int ChunkCount,
    bool HasPrevious, bool HasNext, bool Live, IReadOnlyList<LensCell> Cells);

public sealed record SelectionState(TextRef TextRef, string AnchorChunkId, string ActiveChunkId, int StartIndex, int EndIndex, int ChunkCount);

/// <summary>
/// One surface's lens and selection over one text version. Intents name chunk ids only; offsets from a surface are never trusted.
/// Selection never changes the text. When the text version changes, the selection moves to the chunk covering the same offset.
/// A protected text is the exception to chunking: it is published as ONE masked chunk on one page, with a ref that is not derived from
/// the words, so nothing a surface can observe (chunk, page or cell counts, ids, versions) reveals how long or what the text is. The real
/// text stays in this object only so that an explicit local copy can still copy it.
/// </summary>
public sealed class LensSession(SurfaceMetrics metrics, bool allowRange)
{
    /// <summary>What a masked cell shows, and what a masked preview shows (constant length).</summary>
    public const string Mask = "•••";

    string text = "";
    TextRef hostRef, published;
    bool live, isProtected;
    IReadOnlyList<Chunk> chunks = [];
    int anchor = -1, active = -1, page;
    readonly ProtectedRefIssuer issuer = new();

    public SurfaceMetrics Metrics { get; set; } = metrics;
    /// <summary>The ref the surface sees: the host's for ordinary text, a take-id and counter token for protected text.</summary>
    public TextRef TextRef => published;
    /// <summary>The ref the host gave with the loaded text; only for noticing that the host's text changed. Never published.</summary>
    public TextRef HostRef => hostRef;
    public string Text => text;
    public int ChunkCount => chunks.Count;
    public bool HasText => chunks.Count > 0;
    /// <summary>The loaded text is still being worked on (see contract section 5.2).</summary>
    public bool Live => live;
    /// <summary>
    /// The loaded text belongs to a password or protected destination. Bound to the text at <see cref="Load"/> (or <see cref="SetFlags"/>),
    /// never looked up again from the host later, so the words and the flag that masks them can never come from two different takes.
    /// </summary>
    public bool Protected => isProtected;

    IReadOnlyList<Chunk> BuildChunks()
    {
        if (!isProtected) return StormChunker.Chunk(text, hostRef.Version, Metrics);
        if (string.IsNullOrWhiteSpace(text)) return [];
        return [new Chunk(ProtectedRefIssuer.ChunkId(published), 0, 0, text.Length, Mask, false, false, false)];
    }

    /// <summary>Changes the attributes of the text already loaded. A change of the protected flag re-cuts the text (masked single chunk or ordinary chunks) and puts the selection back at the start.</summary>
    public void SetFlags(bool isLive, bool protectedText)
    {
        live = isLive;
        if (protectedText == isProtected) return;
        isProtected = protectedText;
        published = protectedText ? issuer.Issue(hostRef.TranscriptId, hostRef.Field, text) : hostRef;
        chunks = BuildChunks();
        anchor = active = chunks.Count > 0 ? 0 : -1;
        page = 0;
    }

    /// <summary>Load a text version. Returns true when an existing selection was carried across a version change.</summary>
    public bool Load(TextRef r, string newText, bool isLive, bool protectedText = false)
    {
        // A selection is carried across versions of the SAME transcript (raw to transformed). A different transcript starts at its first chunk.
        bool sameTranscript = hostRef != default && hostRef.TranscriptId == r.TranscriptId;
        bool sameShape = !isProtected && !protectedText; // a masked single chunk has no offsets to carry
        int carryOffset = sameTranscript && sameShape && active >= 0 && active < chunks.Count ? chunks[active].Start : -1;
        bool changed = sameTranscript && hostRef.Version != r.Version;
        hostRef = r; text = newText; live = isLive; isProtected = protectedText;
        published = protectedText ? issuer.Issue(r.TranscriptId, r.Field, newText) : r;
        chunks = BuildChunks();
        if (chunks.Count == 0) { anchor = active = -1; page = 0; return false; }
        if (!sameTranscript) { anchor = active = 0; page = 0; return false; }
        if (carryOffset >= 0 && changed)
        {
            int i = chunks.ToList().FindLastIndex(c => c.Start <= carryOffset);
            anchor = active = Math.Max(0, i);
        }
        else { anchor = Math.Clamp(anchor, 0, chunks.Count - 1); active = Math.Clamp(active, 0, chunks.Count - 1); if (carryOffset < 0) anchor = active = 0; }
        page = active / Metrics.PageSize;
        return changed;
    }

    public void Relayout(SurfaceMetrics m)
    {
        if (hostRef == default) { Metrics = m; return; }
        int offset = active >= 0 && active < chunks.Count ? chunks[active].Start : 0;
        Metrics = m;
        chunks = BuildChunks();
        if (chunks.Count == 0) { anchor = active = -1; page = 0; return; }
        active = anchor = Math.Max(0, chunks.ToList().FindLastIndex(c => c.Start <= offset));
        page = active / m.PageSize;
    }

    public int PageCount => chunks.Count == 0 ? 0 : (chunks.Count + Metrics.PageSize - 1) / Metrics.PageSize;

    /// <summary>
    /// One page of cells. Text is masked when privacy blank is on, when the loaded text is protected, or when the caller says so (never less
    /// masked). A protected text collapses to one masked cell on one page whatever its length, so counts and fill reveal nothing.
    /// </summary>
    public LensPage Page(bool privacyBlank, bool protectedTarget = false)
    {
        if (isProtected || protectedTarget) return MaskedPage();
        int size = Metrics.PageSize, first = page * size;
        int lo = active >= 0 ? Math.Min(anchor, active) : -1, hi = active >= 0 ? Math.Max(anchor, active) : -1;
        var cells = new List<LensCell>();
        for (int k = 0; k < size; k++)
        {
            int i = first + k;
            int r = k / Math.Max(1, Metrics.Cols), c = k % Math.Max(1, Metrics.Cols);
            if (i >= chunks.Count) { cells.Add(new(r, c, "", -1, "", false, "empty", false, false)); continue; }
            var ch = chunks[i];
            string role = lo < 0 || i < lo || i > hi ? "chunk" : lo == hi ? "selected" : i == lo ? "rangeStart" : i == hi ? "rangeEnd" : "inRange";
            string shown = privacyBlank ? Mask : ch.Text;
            cells.Add(new(r, c, ch.Id, i, shown, !privacyBlank && ch.Truncated, role, ch.ContinuesFromPrevious, ch.ContinuesToNext));
        }
        return new(published, "grid", Metrics.Rows, Metrics.Cols, page, PageCount, chunks.Count, page > 0, page < PageCount - 1, live, cells);
    }

    LensPage MaskedPage()
    {
        // The page never depends on the text beyond "there is some": one cell, one page, constant mask, no continuation marks.
        var r = isProtected ? published : issuer.Issue(hostRef.TranscriptId, hostRef.Field, text);
        bool has = chunks.Count > 0;
        int size = Metrics.PageSize;
        var cells = new List<LensCell>();
        for (int k = 0; k < size; k++)
        {
            int row = k / Math.Max(1, Metrics.Cols), col = k % Math.Max(1, Metrics.Cols);
            cells.Add(k == 0 && has ? new(row, col, ProtectedRefIssuer.ChunkId(r), 0, Mask, false, "selected", false, false)
                                    : new(row, col, "", -1, "", false, "empty", false, false));
        }
        return new(r, "grid", Metrics.Rows, Metrics.Cols, 0, has ? 1 : 0, has ? 1 : 0, false, false, live, cells);
    }

    public SelectionState? Selection => active < 0 ? null
        : new(published, chunks[anchor].Id, chunks[active].Id, Math.Min(anchor, active), Math.Max(anchor, active), chunks.Count);

    int IndexOf(string id) => chunks.ToList().FindIndex(c => c.Id == id);

    /// <summary>Clamps to 0..max in long arithmetic, so an accepted delta near int.MaxValue or int.MinValue never wraps around the other end.</summary>
    static int Clamp(long value, int max) => (int)Math.Clamp(value, 0L, Math.Max(0, max));

    public ReasonCode PageBy(int delta)
    {
        if (chunks.Count == 0) return ReasonCode.EmptyTranscript;
        page = Clamp((long)page + delta, PageCount - 1);
        return ReasonCode.None;
    }

    public ReasonCode Set(string chunkId, TextRef? expected = null)
    {
        if (expected is { } e && e != published) return ReasonCode.StaleSelection;
        int i = IndexOf(chunkId);
        if (i < 0) return ReasonCode.StaleSelection;
        anchor = active = i; page = i / Metrics.PageSize;
        return ReasonCode.None;
    }

    /// <summary>Moves the selection, or the active end of a range, by whole chunks. Crosses pages; clamps at the ends.</summary>
    public ReasonCode Step(int delta)
    {
        if (chunks.Count == 0) return ReasonCode.EmptyTranscript;
        if (active < 0) { anchor = active = 0; }
        else
        {
            int to = Clamp((long)active + delta, chunks.Count - 1);
            if (anchor == active) anchor = to;      // single selection moves as one
            active = to;
        }
        page = active / Metrics.PageSize;
        return ReasonCode.None;
    }

    public ReasonCode Extend(string chunkId)
    {
        if (!allowRange) return ReasonCode.UnsupportedIntent;
        int i = IndexOf(chunkId);
        if (i < 0 || active < 0) return ReasonCode.StaleSelection;
        active = i; page = i / Metrics.PageSize;
        return ReasonCode.None;
    }

    /// <summary>Extend by moving the active end one step while the anchor stays put (dial turn with range on).</summary>
    public ReasonCode ExtendBy(int delta)
    {
        if (!allowRange) return ReasonCode.UnsupportedIntent;
        if (active < 0) return ReasonCode.StaleSelection;
        active = Clamp((long)active + delta, chunks.Count - 1); page = active / Metrics.PageSize;
        return ReasonCode.None;
    }

    public ReasonCode Collapse()
    {
        if (!allowRange) return ReasonCode.UnsupportedIntent;
        if (active < 0) return ReasonCode.StaleSelection;
        anchor = active;
        return ReasonCode.None;
    }

    /// <summary>The exact selected text: from the first selected chunk's start to the last one's end.</summary>
    public string? SelectedText()
    {
        if (active < 0) return null;
        int lo = Math.Min(anchor, active), hi = Math.Max(anchor, active);
        int s = chunks[lo].Start, e = chunks[hi].Start + chunks[hi].Length;
        return text[s..e].Trim();
    }

    public ChunkRef? SelectedChunkRef => active < 0 ? null : new(published.TranscriptId, published.Version, chunks[Math.Min(anchor, active)].Id);
}
