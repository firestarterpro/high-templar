namespace HighTemplar.Engine;

public static class TextHygiene
{
    /// <summary>Empty and punctuation-only takes are never inserted.</summary>
    public static ReasonCode Check(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return ReasonCode.EmptyTranscript;
        foreach (char c in text) if (char.IsLetterOrDigit(c)) return ReasonCode.None;
        return ReasonCode.PunctuationOnly;
    }

    public static bool IsInsertable(string? text) => Check(text) == ReasonCode.None;
}
