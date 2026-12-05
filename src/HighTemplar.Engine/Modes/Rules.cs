using System.Text.RegularExpressions;

namespace HighTemplar.Engine;

public sealed record RulesResult(string Text, bool Confident);

/// <summary>Deterministic text rules used before (and sometimes instead of) any model call.</summary>
public static partial class TextRules
{
    [GeneratedRegex(@"\b(?:um+|uh+|uhm|er+m?|hmm+)\b[,.]?", RegexOptions.IgnoreCase)]
    private static partial Regex Filler();
    [GeneratedRegex(@"\b(no wait|wait no|scratch that|i mean|actually no|never mind|or rather|sorry,? i meant)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Correction();
    [GeneratedRegex(@"\b(\w{1,6})(\s+\1\b)+", RegexOptions.IgnoreCase)]
    private static partial Regex Stutter();
    [GeneratedRegex(@"[ \t]{2,}")]
    private static partial Regex Spaces();
    [GeneratedRegex(@"\s+([,.;:!?])")]
    private static partial Regex SpaceBefore();
    [GeneratedRegex(@"\bnew paragraph\b[,.]?", RegexOptions.IgnoreCase)]
    private static partial Regex NewParagraph();
    [GeneratedRegex(@"\bnew line\b[,.]?", RegexOptions.IgnoreCase)]
    private static partial Regex NewLine();
    [GeneratedRegex(@"\bquestion mark\b", RegexOptions.IgnoreCase)]
    private static partial Regex QuestionMark();
    [GeneratedRegex(@"\bexclamation (?:mark|point)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Exclamation();
    [GeneratedRegex(@"\bi\b")]
    private static partial Regex LoneI();
    [GeneratedRegex(@"(^|[.!?]\s+|\n)(\p{Ll})")]
    private static partial Regex SentenceStart();

    public static bool HasSelfCorrection(string s) => Correction().IsMatch(s);

    public static string RemoveFillers(string s)
    {
        string t = Filler().Replace(s, "");
        t = Spaces().Replace(t, " ");
        t = SpaceBefore().Replace(t, "$1");
        return t.Trim().TrimStart(',', ' ');
    }

    public static string SpokenPunctuation(string s)
    {
        s = NewParagraph().Replace(s, "\n\n");
        s = NewLine().Replace(s, "\n");
        s = QuestionMark().Replace(s, "?");
        s = Exclamation().Replace(s, "!");
        return SpaceBefore().Replace(s, "$1");
    }

    /// <summary>Clean mode rules. <see cref="RulesResult.Confident"/> is false when a self-correction or stutter needs judgment.</summary>
    public static RulesResult Clean(string raw, IEnumerable<Preference>? replacements = null)
    {
        bool uncertain = HasSelfCorrection(raw) || Stutter().IsMatch(raw);
        string t = SpokenPunctuation(RemoveFillers(raw));
        foreach (var r in replacements ?? [])
            if (r.Kind == PreferenceKind.Replacement && r.Input.Length > 0)
                t = Regex.Replace(t, $@"\b{Regex.Escape(r.Input)}\b", r.Value, RegexOptions.IgnoreCase);
        t = LoneI().Replace(t, "I");
        t = SentenceStart().Replace(t, m => m.Groups[1].Value + m.Groups[2].Value.ToUpperInvariant());
        if (t.Length > 0 && !".!?…:\n".Contains(t[^1])) t += ".";
        return new(t, !uncertain && t.Length > 0);
    }

    /// <summary>Strict Record: only filler removal and whitespace. No paraphrase, no recasing, no punctuation changes.</summary>
    public static string StrictRecord(string raw) => RemoveFillers(raw);
}
