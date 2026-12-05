namespace HighTemplar.Engine;

public sealed record InsertionOutcome(InsertionStatus Status, ReasonCode Reason, InsertionStrategy Strategy, string Message)
{
    public bool IsSuccess => Status is InsertionStatus.Inserted or InsertionStatus.Copied;
}

/// <summary>Shared by the coordinator and the "insert again" use case. All decisions are pure/testable via doubles.</summary>
public sealed class InsertionPipeline(
    ITargetTracker targets, IInsertionService insertion, IClipboardService clipboard,
    IClock clock, IDiagnostics? diagnostics = null, IEnumerable<AppProfile>? profiles = null)
{
    readonly IDiagnostics _diag = diagnostics ?? new NullDiagnostics();

    public async Task<InsertionOutcome> InsertAsync(Guid takeId, string text, TargetSnapshot start, ClipboardPolicy policy,
        bool userSelectedOtherTarget, CancellationToken ct)
    {
        var now = await targets.CaptureAsync(ct);
        var reason = TargetEvaluator.Evaluate(start, now, userSelectedOtherTarget);

        if (reason == ReasonCode.ProtectedField)
            return Done(takeId, InsertionStatus.Refused, reason, InsertionStrategy.Refused);

        if (reason is not ReasonCode.None and not ReasonCode.TargetElevated)
        {
            // Target problem: nothing is injected. Offer clipboard as recovery when the policy allows overwriting.
            bool copied = await TryCopyFallbackAsync(takeId, text, policy, ct, force: policy == ClipboardPolicy.CopyOnly);
            return Done(takeId, copied ? InsertionStatus.Copied : InsertionStatus.Failed, reason, InsertionStrategy.CopyOnly,
                copied ? "Copied to the clipboard instead." : null);
        }

        var plan = StrategySelector.Select(now, policy, profiles);
        _diag.Record(new StrategySelectedEvent(takeId, clock.UtcNow, plan.Strategy, plan.Profile.Id, plan.Reason));

        if (!plan.IssuesInput)
        {
            bool copied = plan.Strategy == InsertionStrategy.CopyOnly && await TryCopyFallbackAsync(takeId, text, policy, ct, force: policy == ClipboardPolicy.CopyOnly);
            return Done(takeId, copied ? InsertionStatus.Copied : InsertionStatus.Failed,
                plan.Reason == ReasonCode.None && !copied ? ReasonCode.NoInsertionStrategy : plan.Reason, plan.Strategy);
        }

        string? previousText = null;
        long wrote = 0;
        ClipboardPlan? cplan = null;
        if (plan.Strategy != InsertionStrategy.UiaValueWrite)
        {
            ClipboardSnapshot snapshot;
            try { snapshot = await clipboard.CaptureAsync(ct); }
            catch (Exception) when (!ct.IsCancellationRequested)
            { return Done(takeId, InsertionStatus.Failed, ReasonCode.ClipboardUnavailable, plan.Strategy); }
            cplan = ClipboardPolicyDecider.Plan(policy, snapshot);
            if (!cplan.MayOverwrite || !cplan.IssueInput)
                return Done(takeId, InsertionStatus.Failed, cplan.Reason, plan.Strategy);
            previousText = cplan.PreviousText;
            try { wrote = await clipboard.SetTextAsync(text, excludeFromHistory: cplan.RestoreAfterConfirmedInsert, ct); }
            catch (Exception) when (!ct.IsCancellationRequested)
            { return Done(takeId, InsertionStatus.Failed, ReasonCode.ClipboardUnavailable, plan.Strategy); }
        }

        InsertionResult result;
        try { result = await insertion.InsertAsync(new(text, plan, now), ct); }
        catch (Exception) when (!ct.IsCancellationRequested)
        { result = new(InsertionConfirmation.Failed, ReasonCode.InsertionFailed, "", plan.Strategy); }

        bool confirmed = result.Confirmation == InsertionConfirmation.Confirmed;
        var clipboardReason = cplan?.Reason ?? ReasonCode.None;
        if (cplan is { RestoreAfterConfirmedInsert: true } && previousText is not null)
        {
            long seq = await clipboard.GetSequenceNumberAsync(ct);
            var can = ClipboardPolicyDecider.CanRestore(cplan, confirmed, wrote, seq);
            bool restored = false;
            if (can == ReasonCode.None) restored = await clipboard.RestoreTextAsync(previousText, ct);
            clipboardReason = restored ? ReasonCode.None : can == ReasonCode.None ? ReasonCode.ClipboardPreviousContentNotRestorable : can;
            _diag.Record(new ClipboardResultEvent(takeId, clock.UtcNow, policy, restored, clipboardReason));
        }
        else if (cplan is not null)
            _diag.Record(new ClipboardResultEvent(takeId, clock.UtcNow, policy, false, clipboardReason));

        return result.Confirmation switch
        {
            InsertionConfirmation.Confirmed => Done(takeId, InsertionStatus.Inserted, ReasonCode.None, result.Used),
            InsertionConfirmation.Unconfirmed => Done(takeId, InsertionStatus.Unconfirmed, ReasonCode.InsertionUnconfirmed, result.Used),
            _ => Done(takeId, InsertionStatus.Failed,
                result.Reason == ReasonCode.None ? ReasonCode.InsertionFailed : result.Reason, result.Used)
        };
    }

    async Task<bool> TryCopyFallbackAsync(Guid takeId, string text, ClipboardPolicy policy, CancellationToken ct, bool force = false)
    {
        try
        {
            if (!force && policy == ClipboardPolicy.PreservePreviousText)
            {
                var snap = await clipboard.CaptureAsync(ct);
                if (snap.Kind != ClipboardKind.Empty) return false; // do not clobber the user's clipboard on a failure path
            }
            else if (!force)
            {
                var snap = await clipboard.CaptureAsync(ct);
                if (snap.Kind is ClipboardKind.Image or ClipboardKind.Files or ClipboardKind.Rich or ClipboardKind.Unknown)
                    return false; // never silently destroy non-text clipboard content
            }
            await clipboard.SetTextAsync(text, excludeFromHistory: false, ct);
            return true;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return false; }
    }

    InsertionOutcome Done(Guid takeId, InsertionStatus status, ReasonCode reason, InsertionStrategy strategy, string? extra = null)
    {
        _diag.Record(new InsertionResultEvent(takeId, clock.UtcNow, status, strategy, reason));
        string msg = Reasons.Describe(reason) + (extra is null ? "" : " " + extra);
        return new(status, reason, strategy, msg);
    }
}
