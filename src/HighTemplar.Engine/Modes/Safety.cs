using System.Text.RegularExpressions;

namespace HighTemplar.Engine;

public sealed record ClipboardPrep(string Text, bool Truncated, bool Masked);

/// <summary>Clipboard text is masked for key-like strings and capped before it can leave the machine. It is never logged.</summary>
public static partial class ClipboardGuard
{
    [GeneratedRegex(@"\b(?:sk|gsk|ghp|gho|github_pat|xox[abp]|AKIA|AIza)[-_A-Za-z0-9]{10,}|Bearer\s+[A-Za-z0-9._\-]{20,}|(?:password|passwd|pwd|secret|token|api[_-]?key)\s*[:=]\s*\S+|\b[A-Fa-f0-9]{40,}\b|\b[A-Za-z0-9+/_\-]{40,}={0,2}", RegexOptions.IgnoreCase)]
    private static partial Regex Secrets();

    public static ClipboardPrep Prepare(string? text, int tokenCap)
    {
        if (string.IsNullOrWhiteSpace(text)) return new("", false, false);
        string masked = Secrets().Replace(text, "[REDACTED]");
        bool wasMasked = masked != text;
        int maxChars = Math.Max(0, tokenCap) * 4;
        bool truncated = masked.Length > maxChars;
        if (truncated) masked = masked[..maxChars] + "\n[clipboard truncated]";
        return new(masked, truncated, wasMasked);
    }
}

public sealed record ValidationResult(bool Ok, IReadOnlyList<string> MissingLiterals, IReadOnlyList<string> UnknownPaths);

/// <summary>Deterministic check that a rewrite kept every literal and invented no path.</summary>
public static partial class LiteralValidator
{
    [GeneratedRegex(@"[A-Za-z]:\\[^\s""'<>|]+|(?<![\w:/])(?:\.{0,2}/)?(?:[\w.\-]+/){1,}[\w.\-]+|https?://[^\s""'<>]+|(?<=\s|^)--?[A-Za-z][\w\-]*|\b\d[\d.,:/\-]*\d\b|\b\d\b|""[^""\n]{1,80}""", RegexOptions.None)]
    private static partial Regex Literal();

    [GeneratedRegex(@"[A-Za-z]:\\[^\s""'<>|]+|(?<![\w:/])(?:\.{0,2}/)?(?:[\w.\-]+/){1,}[\w.\-]+", RegexOptions.None)]
    private static partial Regex PathLike();

    static string Trim(string s) => s.TrimEnd('.', ',', ';', ')', ']');

    public static ValidationResult Validate(string source, string output, IEnumerable<string>? knownPaths = null)
    {
        string lowerOut = output.ToLowerInvariant();
        var missing = Literal().Matches(source).Select(m => Trim(m.Value)).Where(l => l.Length > 0).Distinct()
            .Where(l => !lowerOut.Contains(l.ToLowerInvariant())).ToList();
        var known = (knownPaths ?? []).Select(p => p.ToLowerInvariant()).ToList();
        string lowerSrc = source.ToLowerInvariant();
        var unknown = PathLike().Matches(output).Select(m => Trim(m.Value)).Distinct()
            .Where(p => !lowerSrc.Contains(p.ToLowerInvariant()) && !known.Any(k => k.Contains(p.ToLowerInvariant()) || p.ToLowerInvariant().Contains(k)))
            .ToList();
        return new(missing.Count == 0 && unknown.Count == 0, missing, unknown);
    }
}
