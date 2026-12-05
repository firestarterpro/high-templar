namespace HighTemplar.Engine;

/// <summary>An edit made by voice to part of a transcript. It produces a derived version; the source text is never replaced.</summary>
public sealed record ChunkEditRequest(ChunkRef Chunk, string SourceText, string SpokenInstruction, DictationMode Mode = DictationMode.Clean)
{
    /// <summary>Largest selection sent to any editor (matches the 64 KiB claim in the research pass; to be verified before use).</summary>
    public const int MaxSourceBytes = 64 * 1024;
}

public sealed record DerivedVersion(Guid Id, ChunkRef Source, string Text, string Instruction, ProviderId Provider, DateTimeOffset Created);

public sealed record ChunkEditResult(bool Ok, DerivedVersion? Version, ReasonCode Reason)
{
    public static ChunkEditResult Fail(ReasonCode r) => new(false, null, r);
}

/// <summary>Edits only text that is already captured. Implementations: a local rule editor, a model-backed editor behind an adapter.</summary>
public interface ISelectedChunkEditor
{
    Task<ChunkEditResult> EditAsync(ChunkEditRequest request, TargetInfo destination, CancellationToken ct);
}

/// <summary>Default when no editor is configured: reports unavailable rather than guessing.</summary>
public sealed class UnavailableChunkEditor : ISelectedChunkEditor
{
    public Task<ChunkEditResult> EditAsync(ChunkEditRequest r, TargetInfo d, CancellationToken ct) =>
        Task.FromResult(ChunkEditResult.Fail(ReasonCode.ProviderNotConfigured));
}

/// <summary>
/// Wraps any text transform provider as a chunk editor. Guards: protected destinations are refused, the selection size is
/// bounded, the derived text must be insertable, and literals in the source (paths, numbers, flags) must survive unless the
/// spoken instruction names them. Existing transform plumbing (and its cap meter) is reused.
/// </summary>
public sealed class TransformChunkEditor(ITransformProvider provider, IClock clock) : ISelectedChunkEditor
{
    public async Task<ChunkEditResult> EditAsync(ChunkEditRequest r, TargetInfo destination, CancellationToken ct)
    {
        if (destination.IsProtectedField) return ChunkEditResult.Fail(ReasonCode.TargetProtectedField);
        if (System.Text.Encoding.UTF8.GetByteCount(r.SourceText) > ChunkEditRequest.MaxSourceBytes) return ChunkEditResult.Fail(ReasonCode.InvalidSettings);
        string instruction = r.SpokenInstruction.Trim();
        if (!TextHygiene.IsInsertable(instruction) || !TextHygiene.IsInsertable(r.SourceText)) return ChunkEditResult.Fail(ReasonCode.EmptyTranscript);

        string combined = $"Edit the SOURCE according to the INSTRUCTION. Return only the edited text.\nINSTRUCTION: {instruction}\nSOURCE:\n{r.SourceText}";
        string output;
        try { output = await provider.TransformAsync(combined, r.Mode, [], null, ct); }
        catch (ProviderException e) { return ChunkEditResult.Fail(e.Reason); }
        if (!TextHygiene.IsInsertable(output)) return ChunkEditResult.Fail(ReasonCode.TransformFailed);

        var check = LiteralValidator.Validate(r.SourceText + " " + instruction, output);
        if (check.UnknownPaths.Count > 0) return ChunkEditResult.Fail(ReasonCode.TransformValidationFailed);
        return new(true, new(Guid.NewGuid(), r.Chunk, output.Trim(), instruction, provider.Id, clock.UtcNow), ReasonCode.None);
    }
}
