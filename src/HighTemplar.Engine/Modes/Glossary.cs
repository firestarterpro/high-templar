using System.Text;
using System.Text.RegularExpressions;

namespace HighTemplar.Engine;

public enum GlossaryKind { Repo, Path, Tool, Person, Term }

/// <summary>One thing the user may forget the exact name of. The file is local-only and protected; it is never committed.</summary>
public sealed record GlossaryEntry(GlossaryKind Kind, string Canonical, IReadOnlyList<string> Aliases, string? Path = null,
    string? Note = null, IReadOnlyList<DictationMode>? Modes = null, IReadOnlyList<string>? Apps = null);

public sealed record Glossary(IReadOnlyList<GlossaryEntry> Entries)
{
    public static readonly Glossary Empty = new([]);
}

public interface IGlossarySource { Glossary Current { get; } }

public sealed class EmptyGlossarySource : IGlossarySource { public Glossary Current => Glossary.Empty; }

public enum HitKind { Exact, Fuzzy, Candidate }

public sealed record GlossaryHit(GlossaryEntry Entry, HitKind Kind, double Score, int Start, int Length, string Spoken);

public sealed record StandingRule(string Text, IReadOnlyList<DictationMode>? Modes = null);

/// <summary>Finds glossary terms in a transcript: exact aliases, one-edit fuzzy matches, and candidates for "whatever I called it".</summary>
public static partial class GlossaryMatcher
{
    public const double SilentFloor = 0.85;

    [GeneratedRegex(@"[\p{L}\p{N}_'’\-]+")]
    private static partial Regex Word();

    [GeneratedRegex(@"\b(whatever i called it|that (?:script|tool|app|repo|project|thing)|the (?:\w+ )?(?:app|tool|script|repo))\b", RegexOptions.IgnoreCase)]
    private static partial Regex Forgotten();

    static string Norm(string s) => string.Join(' ', Word().Matches(s).Select(m => m.Value.ToLowerInvariant()));

    public static IReadOnlyList<GlossaryHit> Match(string text, Glossary glossary, DictationMode mode, string app)
    {
        var tokens = Word().Matches(text).ToArray();
        var hits = new List<GlossaryHit>();
        foreach (var entry in glossary.Entries)
        {
            if (entry.Modes is { Count: > 0 } ms && !ms.Contains(mode)) continue;
            if (entry.Apps is { Count: > 0 } apps && !apps.Contains(app, StringComparer.OrdinalIgnoreCase)) continue;
            foreach (string alias in entry.Aliases.Append(entry.Canonical))
            {
                string a = Norm(alias);
                int n = a.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                if (n == 0 || a.Length < 2) continue;
                for (int i = 0; i + n <= tokens.Length; i++)
                {
                    string window = string.Join(' ', tokens[i..(i + n)].Select(t => t.Value.ToLowerInvariant()));
                    int start = tokens[i].Index, end = tokens[i + n - 1].Index + tokens[i + n - 1].Length;
                    string spoken = text[start..end];
                    if (window == a) hits.Add(new(entry, HitKind.Exact, 1.0, start, end - start, spoken));
                    else if (a.Length >= 5)
                    {
                        int d = Text.Distance(window, a);
                        if (d <= Math.Max(1, (int)(a.Length * 0.15))) hits.Add(new(entry, HitKind.Fuzzy, 1.0 - (double)d / a.Length, start, end - start, spoken));
                    }
                }
            }
        }
        // One hit per span: keep the best, drop overlaps.
        var chosen = new List<GlossaryHit>();
        foreach (var h in hits.OrderByDescending(h => h.Score).ThenByDescending(h => h.Length))
            if (!chosen.Any(c => h.Start < c.Start + c.Length && c.Start < h.Start + h.Length)) chosen.Add(h);

        if (Forgotten().IsMatch(text))
        {
            var words = Word().Matches(text).Select(m => m.Value.ToLowerInvariant()).Where(w => w.Length >= 4).ToHashSet();
            foreach (var entry in glossary.Entries.Where(e => chosen.All(c => c.Entry != e)))
            {
                var vocab = Word().Matches($"{entry.Canonical} {entry.Note} {string.Join(' ', entry.Aliases)}").Select(m => m.Value.ToLowerInvariant());
                int overlap = vocab.Count(w => words.Contains(w));
                if (overlap > 0) chosen.Add(new(entry, HitKind.Candidate, Math.Min(0.7, 0.4 + 0.1 * overlap), -1, 0, ""));
            }
        }
        return chosen.OrderByDescending(h => h.Score).ToList();
    }
}

/// <summary>Deterministic substitution: exact aliases and confident fuzzy matches are replaced by code, not by the model.</summary>
public static class TermResolver
{
    public static string Apply(string text, IEnumerable<GlossaryHit> hits, bool exactOnly = false)
    {
        var sb = new StringBuilder(text);
        foreach (var h in hits.Where(h => h.Kind == HitKind.Exact || (!exactOnly && h.Kind == HitKind.Fuzzy && h.Score >= GlossaryMatcher.SilentFloor))
                     .OrderByDescending(h => h.Start))
            sb.Remove(h.Start, h.Length).Insert(h.Start, h.Entry.Canonical);
        return sb.ToString();
    }
}
