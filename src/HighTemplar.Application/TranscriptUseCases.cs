using HighTemplar.Engine;

namespace HighTemplar.Application;

/// <summary>Actions available on each of the last three transcripts, shared by every control surface.</summary>
public sealed class TranscriptUseCases(RecentTranscripts recent, ITranscriptStore store, ModePipeline pipeline,
    IInsertionService insertion, ITargetService targets, ISettingsSource settings, IClock clock, IDiagnostics diagnostics)
{
    public Task<IReadOnlyList<TranscriptSummary>> ListAsync(CancellationToken ct = default) => recent.SummariesAsync(ct);
    public Task<Transcript?> SelectSlotAsync(int slot, CancellationToken ct = default) => recent.SelectSlotAsync(slot, ct);
    public Task<Transcript?> GetSelectedAsync(CancellationToken ct = default) => recent.GetSelectedAsync(ct);

    async Task<Result<Transcript>> Find(Guid id, CancellationToken ct) =>
        await store.GetAsync(id, ct) is { } t ? Result<Transcript>.Success(t) : Result<Transcript>.Fail(ReasonCode.TranscriptNotFound, "That transcript is no longer stored.");

    /// <summary>Assign a different mode without rewriting. The raw text is untouched.</summary>
    public async Task<Result<Transcript>> AssignModeAsync(Guid id, DictationMode mode, CancellationToken ct = default)
    {
        var found = await Find(id, ct);
        if (!found.Ok) return found;
        var next = found.Value! with { Mode = mode };
        await store.SaveAsync(next, ct);
        return Result<Transcript>.Success(next);
    }

    /// <summary>Rewrite the raw text again, optionally under a new mode. A failure keeps the previous transformed text and the raw text.</summary>
    public async Task<Result<Transcript>> RetransformAsync(Guid id, DictationMode? mode = null, CancellationToken ct = default)
    {
        var found = await Find(id, ct);
        if (!found.Ok) return found;
        // A take dictated into a password or other protected field is never sent to a rewrite provider.
        if (found.Value!.IsProtected()) return Result<Transcript>.Fail(ReasonCode.TargetProtectedField, "This take was dictated into a protected field, so it is not rewritten.");
        var t = found.Value! with { Mode = mode ?? found.Value!.Mode };
        var outcome = await pipeline.RunAsync(new ModeRequest(t.RawText, t.Mode, new TargetInfo { AppLabel = t.TargetApp }, settings.Current, Guid.Empty, t.TakeId), ct);
        bool useful = outcome.Outcome is TransformOutcome.Succeeded or TransformOutcome.Skipped;
        t = outcome.Outcome switch
        {
            TransformOutcome.Succeeded => t with { Mode = outcome.EffectiveMode, TransformedText = outcome.Text, Transform = TransformOutcome.Succeeded, TransformReason = ReasonCode.None, TransformProvider = outcome.By },
            TransformOutcome.Skipped => t with { Mode = outcome.EffectiveMode, TransformedText = null, Transform = TransformOutcome.Skipped, TransformReason = ReasonCode.None },
            _ => t with { Transform = TransformOutcome.Failed, TransformReason = outcome.Reason }
        };
        await store.SaveAsync(t, ct);
        diagnostics.Record(new DiagnosticEvent { Timestamp = clock.UtcNow, Kind = DiagnosticKind.TransformResult, TakeId = t.TakeId,
            Provider = outcome.By, Transform = t.Transform, RetryCount = outcome.Retries, Reason = t.TransformReason });
        return useful ? Result<Transcript>.Success(t) : Result<Transcript>.Fail(t.TransformReason, "The rewrite failed; the raw and previous text are kept.");
    }

    public async Task<Result<InsertionResult>> CopyAsync(Guid id, bool raw = false, CancellationToken ct = default)
    {
        var found = await Find(id, ct);
        if (!found.Ok) return Result<InsertionResult>.Fail(found.Reason, found.Message);
        var result = await insertion.CopyAsync(raw ? found.Value!.RawText : found.Value!.BestText, ct);
        return result.Outcome == InsertionOutcome.CopiedOnly ? Result<InsertionResult>.Success(result) : Result<InsertionResult>.Fail(result.Reason, result.Message);
    }

    /// <summary>
    /// Insert again into whatever destination is current now. Refuses when High Templar itself has focus or the destination is protected,
    /// and refuses a take that was itself dictated into a protected field (its words are never typed into another window).
    /// <see cref="CopyAsync"/> stays available for such a take: copying is an explicit owner action.
    /// </summary>
    public async Task<Result<InsertionResult>> InsertAsync(Guid id, bool raw = false, CancellationToken ct = default)
    {
        var found = await Find(id, ct);
        if (!found.Ok) return Result<InsertionResult>.Fail(found.Reason, found.Message);
        if (found.Value!.IsProtected()) return Result<InsertionResult>.Fail(ReasonCode.TargetProtectedField, TargetEvaluator.Explain(ReasonCode.TargetProtectedField));
        var target = await targets.CaptureAsync(ct);
        var check = TargetEvaluator.Evaluate(target, target);
        if (check != ReasonCode.None && !TargetEvaluator.IsDegradable(check))
            return Result<InsertionResult>.Fail(check, TargetEvaluator.Explain(check));
        var result = await insertion.InsertAsync(new InsertionRequest(target, raw ? found.Value!.RawText : found.Value!.BestText,
            settings.Current.ClipboardPolicy, found.Value.TakeId), ct);
        await store.SaveAsync(found.Value with { LastInsertion = new(result.Outcome, result.Reason, result.Strategy, clock.UtcNow) }, ct);
        return result.Outcome is InsertionOutcome.Confirmed or InsertionOutcome.Unconfirmed or InsertionOutcome.CopiedOnly
            ? Result<InsertionResult>.Success(result)
            : Result<InsertionResult>.Fail(result.Reason, result.Message);
    }
}
