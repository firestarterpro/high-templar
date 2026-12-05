namespace HighTemplar.Engine;

public enum ClipboardKind { Empty, Text, Rich, Image, Files, Unknown }

/// <summary>Snapshot of the clipboard; Text is held in memory only and never logged.</summary>
public sealed record ClipboardSnapshot(ClipboardKind Kind, string? Text, long SequenceNumber);

public interface IClipboardService
{
    Task<ClipboardSnapshot> CaptureAsync(CancellationToken ct);
    /// <summary>Set plain text; returns the clipboard sequence number after the write. excludeFromHistory requests
    /// that Windows clipboard history/cloud sync skip it (best effort; KeepDictatedText cannot hide it from the user).</summary>
    Task<long> SetTextAsync(string text, bool excludeFromHistory, CancellationToken ct);
    Task<bool> RestoreTextAsync(string previousText, CancellationToken ct);
    Task<bool> ClearAsync(CancellationToken ct);
    Task<long> GetSequenceNumberAsync(CancellationToken ct);
}

public sealed record ClipboardPlan(
    bool MayOverwrite,
    bool PlaceDictatedText,
    bool IssueInput,
    bool RestoreAfterConfirmedInsert,
    string? PreviousText,
    ReasonCode Reason);

public static class ClipboardPolicyDecider
{
    public static ClipboardPlan Plan(ClipboardPolicy policy, ClipboardSnapshot previous)
    {
        switch (policy)
        {
            case ClipboardPolicy.CopyOnly:
                // Copy only: put text on the clipboard, never issue insertion input.
                return new(true, true, false, false, null, ReasonCode.None);
            case ClipboardPolicy.KeepDictatedText:
                return previous.Kind is ClipboardKind.Rich or ClipboardKind.Image or ClipboardKind.Files or ClipboardKind.Unknown
                    ? new(true, true, true, false, null, ReasonCode.ClipboardPreviousContentReplaced)
                    : new(true, true, true, false, null, ReasonCode.None);
            default: // PreservePreviousText
                return previous.Kind switch
                {
                    ClipboardKind.Text => new(true, true, true, true, previous.Text, ReasonCode.None),
                    ClipboardKind.Empty => new(true, true, true, false, null, ReasonCode.None),
                    // Never silently destroy images, files or rich content: do not touch the clipboard, no paste.
                    _ => new(false, false, false, false, null, ReasonCode.ClipboardPreviousContentNotRestorable)
                };
        }
    }

    /// <summary>Restore only after a confirmed insert and only if nobody else changed the clipboard since we wrote it.
    /// Never based on a fixed delay.</summary>
    public static ReasonCode CanRestore(ClipboardPlan plan, bool insertionConfirmed, long sequenceWeWrote, long sequenceNow)
    {
        if (!plan.RestoreAfterConfirmedInsert || plan.PreviousText is null) return ReasonCode.None;
        if (!insertionConfirmed) return ReasonCode.InsertionUnconfirmed;
        return sequenceNow == sequenceWeWrote ? ReasonCode.None : ReasonCode.ClipboardChangedByOther;
    }
}
