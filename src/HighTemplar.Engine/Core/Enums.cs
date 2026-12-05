namespace HighTemplar.Engine;

public enum DictationState { Idle, Arming, Listening, Segmenting, Transcribing, Transforming, Inserting, Completed, Failed }
public enum RecordingStyle { Tap, HoldToTalk, HandsFree }
/// <summary>Order matches the prototype Mode enum so migrated numeric values map directly.</summary>
public enum DictationMode { Raw, Clean, Shorthand, PlainEnglish, Formal, Coding, LlmLowUsage, PromptBuilder }
public enum InsertPreference { InsertTransformed, InsertRawOnTransformFailure, HoldForReview, CopyOnly }
public enum ClipboardPolicy { KeepDictatedText, PreservePreviousText, CopyOnly }
public enum TranscriptStatus { Transcribed, Transformed, TransformFailed, HeldForReview, Copied, Inserted, InsertFailed }
public enum InsertionStrategy { UiaValueWrite, ClipboardPaste, TerminalPaste, CopyOnly, Manual, Refused }
public enum PasteGesture { CtrlV, CtrlShiftV, ShiftInsert }
public enum InsertionConfirmation { Confirmed, Unconfirmed, Failed }
public enum InsertionStatus { Inserted, Copied, Refused, Failed, Unconfirmed }
public enum TransformCategory { NotRequired, Succeeded, FailedFellBackToRaw, FailedHeld }

public enum ReasonCode
{
    None, Cancelled, AlreadyActive, NotActive, InternalError, IdleTimeout, EmptyTake, HeldForReview,
    // Target (eight distinct reasons)
    TargetWindowChanged, EditableControlChanged, TargetClosed, TargetElevated, ProtectedField,
    HighTemplarTookFocus, UnsupportedTarget, UserSelectedOtherTarget,
    // Provider
    ProviderUnavailable, ProviderAuthRejected, ProviderRateLimited, ProviderTimeout, ProviderBadResponse,
    ProviderMissingKey, OfflineEngineMissing, TranscriptionFailed,
    // Audio
    AudioDeviceUnavailable, AudioCaptureFailed, NoSpeechDetected,
    // Transform
    TransformFailed, TransformIncomplete,
    // Insert
    InsertionFailed, InsertionUnconfirmed, NoInsertionStrategy,
    // Clipboard
    ClipboardUnavailable, ClipboardPreviousContentNotRestorable, ClipboardPreviousContentReplaced, ClipboardChangedByOther,
    // Persistence
    PersistenceFailed
}

public static class Reasons
{
    public static bool IsTarget(ReasonCode c) => c is ReasonCode.TargetWindowChanged or ReasonCode.EditableControlChanged
        or ReasonCode.TargetClosed or ReasonCode.TargetElevated or ReasonCode.ProtectedField
        or ReasonCode.HighTemplarTookFocus or ReasonCode.UnsupportedTarget or ReasonCode.UserSelectedOtherTarget;

    public static string Describe(ReasonCode c) => c switch
    {
        ReasonCode.None => "OK.",
        ReasonCode.Cancelled => "Cancelled.",
        ReasonCode.AlreadyActive => "A dictation session is already active.",
        ReasonCode.NotActive => "No dictation session is active.",
        ReasonCode.IdleTimeout => "Hands-free session ended after inactivity.",
        ReasonCode.EmptyTake => "The take was empty or punctuation only and was not inserted.",
        ReasonCode.HeldForReview => "Held for review. Insert it from the transcript list.",
        ReasonCode.TargetWindowChanged => "The destination window changed since dictation started.",
        ReasonCode.EditableControlChanged => "The editable field changed inside the destination window.",
        ReasonCode.TargetClosed => "The destination window was closed.",
        ReasonCode.TargetElevated => "The destination runs elevated; Windows blocks input from this app.",
        ReasonCode.ProtectedField => "The destination is a password or protected field. Nothing was inserted.",
        ReasonCode.HighTemplarTookFocus => "High Templar took focus, so the destination is unverified.",
        ReasonCode.UnsupportedTarget => "The destination is not a supported editable target.",
        ReasonCode.UserSelectedOtherTarget => "You selected a different destination.",
        ReasonCode.ProviderUnavailable => "The provider could not be reached.",
        ReasonCode.ProviderAuthRejected => "The provider rejected the API key or model access.",
        ReasonCode.ProviderRateLimited => "The provider rate limit was reached.",
        ReasonCode.ProviderTimeout => "The provider timed out.",
        ReasonCode.ProviderBadResponse => "The provider returned an unusable response.",
        ReasonCode.ProviderMissingKey => "No API key is configured.",
        ReasonCode.OfflineEngineMissing => "Offline transcription files are missing.",
        ReasonCode.TranscriptionFailed => "Transcription failed.",
        ReasonCode.AudioDeviceUnavailable => "The microphone is unavailable.",
        ReasonCode.AudioCaptureFailed => "Audio capture failed.",
        ReasonCode.NoSpeechDetected => "No speech was detected.",
        ReasonCode.TransformFailed => "The rewrite failed; the raw transcript is kept.",
        ReasonCode.TransformIncomplete => "The rewrite was incomplete.",
        ReasonCode.InsertionFailed => "Insertion failed; the transcript is recoverable.",
        ReasonCode.InsertionUnconfirmed => "Insertion could not be confirmed; the transcript is recoverable.",
        ReasonCode.NoInsertionStrategy => "No insertion strategy fits this destination.",
        ReasonCode.ClipboardUnavailable => "The clipboard is unavailable.",
        ReasonCode.ClipboardPreviousContentNotRestorable => "Previous clipboard content (not plain text) cannot be safely restored.",
        ReasonCode.ClipboardPreviousContentReplaced => "Previous non-text clipboard content was replaced by the dictated text.",
        ReasonCode.ClipboardChangedByOther => "The clipboard changed during insertion; it was not restored.",
        ReasonCode.PersistenceFailed => "The transcript could not be saved.",
        _ => "Unexpected internal error."
    };
}
