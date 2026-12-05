namespace HighTemplar.Engine;

/// <summary>A compact manifest sent with a rewrite. Built by code within the mode's token budget; the model never sees the whole glossary.</summary>
public sealed record ContextPack(IReadOnlyList<string> Lines, string? Clipboard, int EstimatedTokens,
    bool ClipboardUsed, bool ClipboardTruncated, bool ClipboardMasked)
{
    public static readonly ContextPack Empty = new([], null, 0, false, false, false);
}

public static class ContextPackBuilder
{
    public static ContextPack Build(ModeSpec spec, IReadOnlyList<GlossaryHit> hits, IEnumerable<StandingRule> rules,
        TargetInfo target, string? clipboard, int clipboardTokenCap)
    {
        var lines = new List<string>();
        int used = 0;
        bool Add(string line)
        {
            int cost = Text.Tokens(line) + 1;
            if (used + cost > spec.PackTokens) return false;
            lines.Add(line); used += cost; return true;
        }

        if (spec.PackTokens > 0)
        {
            foreach (var r in rules.Where(r => r.Modes is null || r.Modes.Contains(spec.Mode))) Add("rule: " + r.Text);
            foreach (var h in hits)
            {
                string path = h.Entry.Path is { Length: > 0 } p ? $" ({p})" : "";
                string note = h.Kind == HitKind.Candidate && h.Entry.Note is { Length: > 0 } n ? $" - {n}" : "";
                string prefix = h.Kind == HitKind.Candidate ? "possible: " : "known: ";
                if (!Add($"{prefix}{h.Entry.Canonical}{path}{note}")) break;
            }
            if (target.AppLabel.Length > 0) Add($"target app: {target.AppLabel}");
        }

        string? clip = null;
        bool truncated = false, masked = false;
        if (spec.UsesClipboard && !string.IsNullOrWhiteSpace(clipboard))
        {
            var prep = ClipboardGuard.Prepare(clipboard, clipboardTokenCap);
            clip = prep.Text; truncated = prep.Truncated; masked = prep.Masked;
            used += Text.Tokens(clip);
        }
        return new(lines, clip, used, clip is not null, truncated, masked);
    }
}
