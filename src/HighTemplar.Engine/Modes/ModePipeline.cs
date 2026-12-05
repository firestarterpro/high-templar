namespace HighTemplar.Engine;

public sealed record ModeRequest(string Raw, DictationMode Mode, TargetInfo Target, DictationSettings Settings, Guid SessionId, Guid TakeId);

public sealed record ModeOutcome(TransformOutcome Outcome, string? Text, ReasonCode Reason, int Retries, ProviderId By,
    DictationMode EffectiveMode, ContextPack Pack);

/// <summary>
/// The rewrite step for every mode: no call, rules only, rules first, or model. Builds the context pack, substitutes known names by code,
/// calls the provider with bounded retry, validates literals, and never touches the raw transcript.
/// </summary>
public sealed class ModePipeline(ITransformProvider transformer, RetryPolicy retry, IGlossarySource glossary, IUsageMeter meter, IClock clock,
    IClipboardReader? clipboard = null, PreferenceBook? book = null)
{
    public async Task<ModeOutcome> RunAsync(ModeRequest r, CancellationToken ct)
    {
        var spec = ModeCatalog.Get(r.Mode);
        var mode = spec.Mode;
        var terms = spec.Path == ModePath.NoCall ? Glossary.Empty : ReadGlossary();
        var hits = spec.Path == ModePath.NoCall ? [] : GlossaryMatcher.Match(r.Raw, terms, mode, r.Target.AppLabel);

        if (spec.Path == ModePath.NoCall)
            return new(TransformOutcome.Skipped, null, ReasonCode.None, 0, ProviderId.None, mode, ContextPack.Empty);

        if (spec.Path == ModePath.RulesOnly)
            return new(TransformOutcome.Succeeded, TextRules.StrictRecord(TermResolver.Apply(r.Raw, hits, exactOnly: true)),
                ReasonCode.None, 0, ProviderId.None, mode, ContextPack.Empty);

        string prepared = TermResolver.Apply(r.Raw, hits);

        if (spec.Path == ModePath.RulesFirst)
        {
            var rules = TextRules.Clean(prepared, book?.Relevant(r.Target.AppLabel, PreferenceKind.Replacement));
            if (rules.Confident)
                return new(TransformOutcome.Succeeded, rules.Text, ReasonCode.None, 0, ProviderId.None, mode, ContextPack.Empty);
        }

        if (meter.Snapshot(r.Settings.Caps).TextTokenFraction >= 1 || meter.Snapshot(r.Settings.Caps).TextRequestFraction >= 1)
            return new(TransformOutcome.Failed, null, ReasonCode.DailyCapReached, 0, ProviderId.None, mode, ContextPack.Empty);

        string? clip = null;
        if (spec.UsesClipboard && clipboard is not null)
        {
            try { clip = await clipboard.ReadTextAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { clip = null; }
        }
        var pack = ContextPackBuilder.Build(spec, hits, r.Settings.StandingRules, r.Target, clip, r.Settings.Caps.ClipboardTokenCap);

        // Admission before each call: the estimate (the prompt plus a reply about as long as the text) is counted against the minute window now.
        // A full window that does not free within the wait bound skips the call, so the raw text is held or inserted by the usual mode rules.
        long inputEstimate = Text.Tokens(prepared) + pack.EstimatedTokens + 180;
        long admitTokens = inputEstimate + Text.Tokens(prepared);
        bool called = false;
        var call = await retry.ExecuteAsync(async c =>
        {
            await ProviderLimiting.AdmitTextOrThrowAsync(meter, admitTokens, r.Settings.Caps, c);
            called = true;
            return await transformer.TransformAsync(prepared, mode, r.Settings.VocabularyHints, pack, c);
        }, ct);
        // Only a successful call is usage; a failed or rate-limited attempt is not billed as a request or as tokens. The rate-limit hit still counts.
        bool rateLimited = call.Reason == ReasonCode.ProviderRateLimited;
        if (call.Ok || rateLimited)
            meter.RecordText(call.Ok ? 1 : 0, call.Ok ? inputEstimate : 0, call.Ok ? Text.Tokens(call.Value) : 0, rateLimited);
        if (!call.Ok)
            return new(TransformOutcome.Failed, null, call.Reason, call.Retries, called ? transformer.Id : ProviderId.None, mode, pack);
        string output = call.Value!.Trim();
        if (!TextHygiene.IsInsertable(output))
            return new(TransformOutcome.Failed, null, ReasonCode.TransformFailed, call.Retries, transformer.Id, mode, pack);

        if (spec.ValidateLiterals)
        {
            var check = LiteralValidator.Validate(prepared, output, terms.Entries.Select(e => e.Path).Where(p => !string.IsNullOrEmpty(p))!);
            if (!check.Ok)
                return new(TransformOutcome.Failed, null, ReasonCode.TransformValidationFailed, call.Retries, transformer.Id, mode, pack);
        }
        if (mode == DictationMode.Handoff)
            output = $"Handoff {DateOnly.FromDateTime(clock.UtcNow.UtcDateTime):yyyy-MM-dd}\n\n{output}";
        return new(TransformOutcome.Succeeded, output, ReasonCode.None, call.Retries, transformer.Id, mode, pack);
    }

    /// <summary>A glossary that cannot be read must cost the user the glossary, never the take: it degrades to no glossary.</summary>
    Glossary ReadGlossary()
    {
        try { return glossary.Current ?? Glossary.Empty; }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return Glossary.Empty; }
    }
}
