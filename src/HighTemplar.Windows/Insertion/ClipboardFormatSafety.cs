using HighTemplar.Engine;

namespace HighTemplar.Windows.Insertion;

/// <summary>Clipboard format classification. Pure, so the "never destroy rich content" rule is testable without a clipboard.</summary>
public enum ClipboardFormatKind { Text, HistoryMarker, NonText }

/// <summary>What the previous clipboard held, as far as restoring is concerned.</summary>
public sealed record ClipboardSafety(bool IsEmpty, bool HasText, bool HasNonTextContent, bool WasExcludedFromHistory, IReadOnlyList<string> NonTextFormats)
{
    /// <summary>True only when the previous content is plain text (or nothing) and nothing else would be lost.</summary>
    public bool CanRestoreText => !HasNonTextContent && HasText;
}

public static class ClipboardFormatSafety
{
    public const uint CfText = 1, CfOemText = 7, CfUnicodeText = 13, CfLocale = 16;
    public const string ExcludeFromMonitor = "ExcludeClipboardContentFromMonitorProcessing";
    public const string CanIncludeInHistory = "CanIncludeInClipboardHistory";
    public const string CanUploadToCloud = "CanUploadToCloudClipboard";

    static readonly HashSet<string> Markers = new(StringComparer.OrdinalIgnoreCase)
    {
        ExcludeFromMonitor, CanIncludeInHistory, CanUploadToCloud, "Clipboard Viewer Ignore"
    };

    /// <summary>
    /// Plain text families are restorable. History/cloud markers are metadata and are re-applied on restore.
    /// HTML, RTF, images, files and every private or unknown format count as non-text: restoring text alone would silently drop them.
    /// </summary>
    public static ClipboardFormatKind Classify(uint id, string? name)
    {
        if (id is CfText or CfOemText or CfUnicodeText or CfLocale) return ClipboardFormatKind.Text;
        if (name is not null && Markers.Contains(name)) return ClipboardFormatKind.HistoryMarker;
        return ClipboardFormatKind.NonText;
    }

    public static ClipboardSafety Assess(IEnumerable<(uint Id, string? Name)> formats)
    {
        bool any = false, text = false, excluded = false;
        var nonText = new List<string>();
        foreach (var (id, name) in formats)
        {
            any = true;
            switch (Classify(id, name))
            {
                case ClipboardFormatKind.Text: text |= id is CfText or CfUnicodeText or CfOemText; break;
                case ClipboardFormatKind.HistoryMarker:
                    excluded |= string.Equals(name, ExcludeFromMonitor, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(name, CanIncludeInHistory, StringComparison.OrdinalIgnoreCase);
                    break;
                default: nonText.Add(name ?? $"#{id}"); break;
            }
        }
        return new ClipboardSafety(!any, text, nonText.Count > 0, excluded, nonText);
    }
}

/// <summary>How the dictated text is written. History flags only when the policy treats the text as transient.</summary>
public sealed record ClipboardWriteOptions(bool ExcludeFromHistory)
{
    /// <summary>
    /// Keep dictated text and copy only leave a copy the user may want to find again, including in Win+V history.
    /// Preserve previous text means the dictated text is transient, so it is kept out of history and cloud sync.
    /// </summary>
    public static ClipboardWriteOptions For(ClipboardPolicy policy) => new(policy == ClipboardPolicy.PreservePreviousText);
}

/// <summary>Read-back comparison used to decide Confirmed versus Unconfirmed. Never reads password fields (callers refuse those first).</summary>
public static class ReadBackEvidence
{
    /// <summary>True when the value now contains the text more often than before, so the insertion is visible in the control.</summary>
    public static bool Confirms(string? before, string? after, string inserted)
    {
        if (after is null || inserted.Length == 0) return false;
        string needle = Normalize(inserted).Trim();
        if (needle.Length == 0) return false;
        return Count(Normalize(after), needle) > Count(Normalize(before ?? ""), needle);
    }

    static string Normalize(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');

    static int Count(string haystack, string needle)
    {
        int count = 0, i = 0;
        while ((i = haystack.IndexOf(needle, i, StringComparison.Ordinal)) >= 0) { count++; i += needle.Length; }
        return count;
    }
}
