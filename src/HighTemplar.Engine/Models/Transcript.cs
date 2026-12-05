namespace HighTemplar.Engine;

public sealed record InsertionRecord(
    InsertionOutcome Outcome, ReasonCode Reason, InsertionStrategy Strategy, DateTimeOffset At);

/// <summary>
/// One successful transcription. Raw and transformed text are separate fields: a failed or later rewrite never overwrites <see cref="RawText"/>.
/// </summary>
public sealed record Transcript
{
    public required Guid Id { get; init; }
    public required Guid TakeId { get; init; }
    public required DateTimeOffset Captured { get; init; }
    public required string RawText { get; init; }
    public string? TransformedText { get; init; }
    public DictationMode Mode { get; init; } = DictationMode.Clean;
    public TransformOutcome Transform { get; init; } = TransformOutcome.NotAttempted;
    public ReasonCode TransformReason { get; init; } = ReasonCode.None;
    public ProviderId Provider { get; init; } = ProviderId.None;
    /// <summary>Who produced the rewrite: None means the local rules, not a model.</summary>
    public ProviderId TransformProvider { get; init; } = ProviderId.None;
    /// <summary>Full transcription when a spoken mode prefix was stripped from <see cref="RawText"/>.</summary>
    public string? HeardText { get; init; }
    /// <summary>Display label of the destination app when known. Stored with the transcript, never written to diagnostics.</summary>
    public string TargetApp { get; init; } = "";
    public InsertionRecord? LastInsertion { get; init; }
    /// <summary>
    /// Sticky: the take was dictated into (or refused for) a password or protected field. Set at the first save, before any rewrite or
    /// insertion result exists, and never cleared, so every consumer masks the text from the first moment whatever happens to
    /// <see cref="LastInsertion"/> later. Old stored transcripts read as false (the field is a backward compatible JSON addition).
    /// </summary>
    public bool ProtectedDestination { get; init; }

    /// <summary>Best text to hand to a control surface: transformed when it exists, else raw.</summary>
    public string BestText => TransformedText is { Length: > 0 } t ? t : RawText;
}

public sealed record TranscriptSummary(Guid Id, DateTimeOffset Captured, DictationMode Mode, TransformOutcome Transform,
    InsertionOutcome LastInsertion, int Slot);
