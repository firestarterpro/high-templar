namespace HighTemplar.Engine;

// Extension points defined ahead of the companion phase. Contracts only: no Parakeet, Silero or Handy code is included.
// Existing contracts are reused, not duplicated: ITranscriptionProvider and TranscriptionRequest (Abstractions.cs),
// ITranscriptStore (history), IGlossarySource (vocabulary source) and UsageMeter (cost and caps).

/// <summary>Which text a stage holds. Live preview may differ from the final transcript; raw is always saved before any transform.</summary>
public enum TranscriptStage { LivePreview, Raw, Final, Transformed }

/// <summary>Result of a transcription call. Providers that only return text are wrapped with <see cref="FromText"/>.</summary>
public sealed record TranscriptionResult(string Text, TranscriptStage Stage = TranscriptStage.Raw, string? Language = null,
    IReadOnlyList<string>? Warnings = null)
{
    public static TranscriptionResult FromText(string text) => new(text);
}

/// <summary>What a provider can do, so the router and settings can choose without provider-specific code.</summary>
public sealed record ProviderCapabilities(
    bool IsLocal, bool NeedsNetwork, bool SupportsVocabulary, bool SupportsLivePreview, bool SupportsLanguageDetection,
    bool IsExperimental = false, bool IsMetered = false);

/// <summary>Optional: a provider that describes itself. Absence means "unknown", never "unsupported".</summary>
public interface IProviderCapabilitySource { ProviderCapabilities Capabilities { get; } }

public sealed record SpeechSpan(int StartMs, int EndMs);

/// <summary>Replaceable voice-activity stage between capture and transcription, so every provider gets the same cleaned audio.</summary>
public interface IVoiceActivityDetector
{
    IReadOnlyList<SpeechSpan> Detect(ReadOnlyMemory<short> samples, int sampleRate);
}

/// <summary>Treats the whole recording as speech. The default until a real detector (for example Silero) is evaluated.</summary>
public sealed class PassThroughVad : IVoiceActivityDetector
{
    public IReadOnlyList<SpeechSpan> Detect(ReadOnlyMemory<short> samples, int sampleRate) =>
        samples.Length == 0 ? [] : [new(0, (int)((long)samples.Length * 1000 / sampleRate))];
}

public sealed record VocabularyTerm(string Canonical, IReadOnlyList<string> Aliases, string Source);

/// <summary>One vocabulary for all providers; each provider takes the subset or format it supports. Storage Index can be a source later.</summary>
public interface ICustomVocabularyProvider
{
    IReadOnlyList<VocabularyTerm> Terms(string? project = null);
}

public sealed class GlossaryVocabularyProvider(IGlossarySource glossary) : ICustomVocabularyProvider
{
    public IReadOnlyList<VocabularyTerm> Terms(string? project = null) =>
        glossary.Current.Entries.Select(e => new VocabularyTerm(e.Canonical, e.Aliases, "glossary")).ToList();

    /// <summary>Flat hint list for providers that take plain words, capped (providers degrade with very long lists).</summary>
    public static IReadOnlyList<string> ToHints(IEnumerable<VocabularyTerm> terms, int max = 100) =>
        terms.Select(t => t.Canonical).Distinct(StringComparer.OrdinalIgnoreCase).Take(max).ToList();
}

/// <summary>
/// One insertion attempt as a record, so a missed insertion never means a lost transcript. The previous clipboard text is kept in
/// memory only: it must never be persisted, logged or sent to diagnostics.
/// </summary>
public sealed record InsertionTransaction(
    Guid TakeId,
    TargetInfo Target,
    string IntendedText,
    InsertionStrategy Strategy,
    InsertionOutcome Outcome,
    ReasonCode Reason,
    string RecoveryText,
    string? PreviousClipboardText = null)
{
    public bool NeedsRecovery => Outcome is not InsertionOutcome.Confirmed and not InsertionOutcome.NotAttempted;
}

/// <summary>Local recoverable history: the existing store plus retention and clearing. Audio retention is off unless the owner enables it.</summary>
public interface ITranscriptHistoryStore : ITranscriptStore
{
    int RetentionCount { get; }
    bool RetainAudio { get; }
    Task ClearAsync(CancellationToken ct);
}

/// <summary>Stable reference to a chunk of a specific text version. Logi Cool J holds these opaque ids and never the text.</summary>
public readonly record struct ChunkRef(Guid TranscriptId, string TextVersion, string ChunkId);

/// <summary>Recent insertion attempts, newest first. In memory only: transactions can hold the dictated text, so they are never persisted or logged.</summary>
public interface IInsertionTransactionLog
{
    void Add(InsertionTransaction transaction);
    IReadOnlyList<InsertionTransaction> Recent(int count);
    /// <summary>Newest transaction that still needs the owner's attention (not confirmed, not skipped).</summary>
    InsertionTransaction? LatestNeedingRecovery();
}

public sealed class InsertionTransactionLog(int capacity = 10) : IInsertionTransactionLog
{
    readonly object gate = new();
    readonly List<InsertionTransaction> items = [];

    public void Add(InsertionTransaction t)
    {
        lock (gate) { items.Insert(0, t); if (items.Count > capacity) items.RemoveRange(capacity, items.Count - capacity); }
    }

    public IReadOnlyList<InsertionTransaction> Recent(int count) { lock (gate) return items.Take(count).ToList(); }

    public InsertionTransaction? LatestNeedingRecovery() { lock (gate) return items.FirstOrDefault(t => t.NeedsRecovery); }
}
