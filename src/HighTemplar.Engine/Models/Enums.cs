namespace HighTemplar.Engine;

/// <summary>Transformation modes carried over from the prototype. Numeric values match the prototype's persisted enum.</summary>
public enum DictationMode { Raw = 0, Clean = 1, Shorthand = 2, PlainEnglish = 3, Formal = 4, Coding = 5, LlmLowUsage = 6, PromptBuilder = 7,
    // 2.0 modes (append only; 0-7 stay put because the prototype's saved state uses those numbers). 12 is reserved.
    CodexAgent = 8, CopilotChat = 9, Handoff = 10, StrictRecord = 11, Tight = 13, ClipToText = 14, GroceryList = 15, FastText = 16, Banter = 17 }

public enum RecordingStyle { Tap, Hold, HandsFree }

public enum DictationState { Idle, Arming, Listening, Segmenting, Transcribing, Transforming, Inserting, Completed, Failed }

/// <summary>What to do with a finished take. Four user-facing choices from directive section 7.</summary>
public enum InsertPreference
{
    /// <summary>Insert transformed text. If the rewrite fails the take is held, not inserted.</summary>
    InsertTransformed,
    /// <summary>Insert transformed text; fall back to the raw text when the rewrite fails.</summary>
    InsertRawOnTransformFailure,
    /// <summary>Never insert automatically; keep the transcript for review.</summary>
    HoldForReview,
    /// <summary>Put the text on the clipboard only; no input is issued.</summary>
    CopyOnly
}

public enum ClipboardPolicy { KeepDictatedText, PreservePreviousText, CopyOnly }

public enum ProviderId { None, Groq, OfflineWhisper, Other, Gemini, Parakeet }

public enum TransformOutcome { NotAttempted, Skipped, Succeeded, Failed }

public enum InsertionStrategy { None, UiaValue, ClipboardPaste, TerminalPaste, CopyOnly, Manual }

public enum InsertionOutcome
{
    NotAttempted,
    /// <summary>Evidence shows the target now holds the text.</summary>
    Confirmed,
    /// <summary>Input was issued but nothing confirms the target consumed it. Never reported as success.</summary>
    Unconfirmed,
    Refused,
    Failed,
    CopiedOnly,
    Held
}

public enum TakeOutcome { Inserted, InsertionUnconfirmed, Held, CopiedOnly, NothingToInsert, Cancelled, Failed }

/// <summary>Capability class of a destination. Coarse on purpose: diagnostics never carry process names.</summary>
public enum TargetClass { Unknown, PlainEditor, Word, OutlookCompose, BrowserEditable, ElectronEditor, WindowsTerminal, LegacyTerminal, Elevated, Protected }

/// <summary>
/// Stable machine-readable reasons. Never collapse the eight target reasons into one "focus moved" message.
/// </summary>
public enum ReasonCode
{
    None = 0,

    // Destination (directive section 8): the eight distinct target conditions.
    TargetWindowChanged = 100,
    TargetControlChanged,
    TargetClosed,
    TargetElevated,
    TargetProtectedField,
    HighTemplarTookFocus,
    TargetUnsupported,
    UserSelectedOtherTarget,
    TargetProtectionUnverified,

    // Audio
    AudioDeviceUnavailable = 200,
    AudioTooShort,
    NoSpeechDetected,
    IdleStopped,

    // Providers
    ProviderNotConfigured = 300,
    ProviderAuth,
    ProviderRateLimited,
    ProviderTimeout,
    ProviderUnavailable,
    ProviderNetwork,
    ProviderBadResponse,
    OfflineEngineMissing,
    OfflineEngineFailed,
    /// <summary>High Templar's own per-minute, per-hour or per-day provider limit was full, so no call was made (not a 429 from the provider).</summary>
    ProviderLimitReached,

    // Text
    EmptyTranscript = 400,
    PunctuationOnly,
    TransformFailed,
    TransformValidationFailed,
    DailyCapReached,

    // Insertion and clipboard
    InsertionFailed = 500,
    InsertionUnconfirmed,
    InsertionRefused,
    ClipboardRestoreSkippedRichContent,
    ClipboardRestoreSkippedPolicy,
    ClipboardRestoreSkippedUnconfirmed,
    HeldForReview,
    CopiedOnly,

    // Lifecycle
    Cancelled = 600,
    PersistenceFailed,
    InvalidTransition,
    AlreadyRunning,
    TranscriptNotFound,
    InternalError,

    // Context, research and surfaces
    InvalidSettings = 700,
    StaleSelection,
    ResearchUnavailable,
    CredentialUnavailable,
    UnsupportedIntent,
    VersionMismatch,

    // Appended last so stored numeric codes keep their values
    ClipboardRestored = 800
}
