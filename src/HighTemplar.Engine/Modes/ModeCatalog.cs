namespace HighTemplar.Engine;

public enum ModeTier { Core, Prefix, Hidden }
public enum ModePath { NoCall, RulesOnly, RulesFirst, Model }

/// <summary>Everything the pipeline needs to know about a mode, as data.</summary>
public sealed record ModeSpec(DictationMode Mode, string Name, ModeTier Tier, int Slot, ModePath Path, int PackTokens,
    bool UsesClipboard, bool ValidateLiterals, string[] Prefixes, DictationMode? MapsTo = null);

public static class ModeCatalog
{
    public static readonly IReadOnlyList<ModeSpec> All =
    [
        new(DictationMode.Raw, "Raw", ModeTier.Core, 1, ModePath.NoCall, 0, false, false, []),
        new(DictationMode.Clean, "Clean", ModeTier.Core, 2, ModePath.RulesFirst, 150, false, false, []),
        new(DictationMode.CodexAgent, "Codex / Agent", ModeTier.Core, 3, ModePath.Model, 800, true, true, []),
        new(DictationMode.CopilotChat, "Copilot / Chat", ModeTier.Core, 4, ModePath.Model, 300, false, false, []),
        new(DictationMode.Tight, "Tight", ModeTier.Core, 5, ModePath.Model, 300, false, true, []),
        new(DictationMode.Handoff, "Handoff", ModeTier.Core, 6, ModePath.Model, 800, true, true, []),
        new(DictationMode.ClipToText, "Clip-to-Text", ModeTier.Prefix, 0, ModePath.Model, 300, true, false, ["text clip"]),
        new(DictationMode.GroceryList, "Grocery List", ModeTier.Prefix, 0, ModePath.Model, 0, true, false, ["grocery"]),
        new(DictationMode.FastText, "Fast Text", ModeTier.Prefix, 0, ModePath.Model, 0, true, false, ["quick text"]),
        new(DictationMode.Banter, "Banter", ModeTier.Prefix, 0, ModePath.Model, 0, true, false, ["hype", "roast"]),
        new(DictationMode.StrictRecord, "Strict Record", ModeTier.Prefix, 0, ModePath.RulesOnly, 0, false, false, ["strict record"]),
        new(DictationMode.PlainEnglish, "Plain English", ModeTier.Hidden, 0, ModePath.Model, 0, false, false, []),
        // Retired prototype modes keep their numbers so saved state still loads; they map forward.
        new(DictationMode.Shorthand, "Shorthand", ModeTier.Hidden, 0, ModePath.Model, 300, false, true, [], DictationMode.Tight),
        new(DictationMode.LlmLowUsage, "LLM Low-Usage", ModeTier.Hidden, 0, ModePath.Model, 300, false, true, [], DictationMode.Tight),
        new(DictationMode.PromptBuilder, "Prompt Builder", ModeTier.Hidden, 0, ModePath.Model, 800, true, true, [], DictationMode.CodexAgent),
        new(DictationMode.Coding, "Coding", ModeTier.Hidden, 0, ModePath.Model, 800, true, true, [], DictationMode.CodexAgent),
        new(DictationMode.Formal, "Formal", ModeTier.Hidden, 0, ModePath.RulesFirst, 150, false, false, [], DictationMode.Clean)
    ];

    static readonly Dictionary<DictationMode, ModeSpec> Index = All.ToDictionary(m => m.Mode);

    public static DictationMode Canonical(DictationMode mode) => Index.TryGetValue(mode, out var s) && s.MapsTo is { } to ? to : mode;

    public static ModeSpec Get(DictationMode mode) => Index[Canonical(mode)];

    /// <summary>What a mode picker shows: the six console slots in order, then the prefix modes.</summary>
    public static IReadOnlyList<ModeSpec> Visible => All.Where(m => m.Tier != ModeTier.Hidden).OrderBy(m => m.Tier).ThenBy(m => m.Slot).ToList();
}

public sealed record PrefixMatch(DictationMode Mode, string Remainder);

/// <summary>
/// Spoken mode prefixes ("Grocery: milk, eggs"). Done by code after transcription: the first four words are matched
/// case-insensitively with one edit of tolerance per word. A one-word prefix must be followed by punctuation so ordinary
/// sentences that merely start with the word are not hijacked.
/// </summary>
public static class PrefixRouter
{
    static readonly char[] Delimiters = [':', ',', '.', '-', '–', '—', ';'];

    public static PrefixMatch? Route(string raw)
    {
        var words = new List<(string Word, int End, bool Delimited)>();
        int i = 0;
        while (i < raw.Length && words.Count < 4)
        {
            while (i < raw.Length && !char.IsLetterOrDigit(raw[i])) i++;
            int start = i;
            while (i < raw.Length && (char.IsLetterOrDigit(raw[i]) || raw[i] == '\'')) i++;
            if (i == start) break;
            int end = i;
            int j = i;
            while (j < raw.Length && char.IsWhiteSpace(raw[j])) j++;
            bool delimited = i < raw.Length && Array.IndexOf(Delimiters, raw[i]) >= 0;
            words.Add((raw[start..end].ToLowerInvariant(), end, delimited));
        }
        foreach (var spec in ModeCatalog.All.Where(m => m.Prefixes.Length > 0))
            foreach (string prefix in spec.Prefixes)
            {
                var parts = prefix.Split(' ');
                if (words.Count < parts.Length) continue;
                bool ok = true;
                for (int k = 0; k < parts.Length && ok; k++) ok = Close(words[k].Word, parts[k]);
                if (!ok) continue;
                var last = words[parts.Length - 1];
                if (parts.Length == 1 && !last.Delimited) continue;
                string rest = raw[last.End..].TrimStart(Delimiters).TrimStart();
                if (rest.Length == 0) continue;
                return new PrefixMatch(spec.Mode, rest);
            }
        return null;
    }

    static bool Close(string heard, string wanted) =>
        heard == wanted || (wanted.Length >= 5 && Text.Distance(heard, wanted) <= 1);
}

static class Text
{
    public static int Distance(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    public static int Tokens(string? s) => string.IsNullOrEmpty(s) ? 0 : (s.Length + 3) / 4;
}
