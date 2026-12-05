using HighTemplar.Engine;

namespace HighTemplar.Presentation;

/// <summary>Readable explanation for every <see cref="ReasonCode"/>. A test requires an entry for each enum value.</summary>
public static class ReasonText
{
    public static string Describe(ReasonCode code) => code switch
    {
        ReasonCode.None => "",

        ReasonCode.TargetWindowChanged or ReasonCode.TargetControlChanged or ReasonCode.TargetClosed or ReasonCode.TargetElevated
            or ReasonCode.TargetProtectedField or ReasonCode.HighTemplarTookFocus or ReasonCode.TargetUnsupported
            or ReasonCode.UserSelectedOtherTarget => TargetEvaluator.Explain(code),

        ReasonCode.AudioDeviceUnavailable => "The microphone could not be opened or was disconnected. Pick another input in Settings.",
        ReasonCode.AudioTooShort => "That recording was too short to transcribe.",
        ReasonCode.NoSpeechDetected => "No speech was detected.",
        ReasonCode.IdleStopped => "Recording stopped after a period without speech.",

        ReasonCode.ProviderNotConfigured => "No transcription provider is set up. Add a Groq API key in Settings, or choose the offline engine.",
        ReasonCode.ProviderAuth => "The provider rejected the API key or model access. Check the key in Settings.",
        ReasonCode.ProviderRateLimited => "The provider rate limit was reached. Try again in a moment.",
        ReasonCode.ProviderTimeout => "The provider did not answer in time.",
        ReasonCode.ProviderUnavailable => "The provider is temporarily unavailable.",
        ReasonCode.ProviderNetwork => "The provider could not be reached. Check the network connection.",
        ReasonCode.ProviderBadResponse => "The provider sent a response High Templar could not use.",
        ReasonCode.OfflineEngineMissing => "The offline engine is not installed, so offline transcription is unavailable.",
        ReasonCode.OfflineEngineFailed => "The offline engine failed while transcribing.",

        ReasonCode.EmptyTranscript => "The transcription came back empty.",
        ReasonCode.PunctuationOnly => "The transcription held only punctuation, so it was skipped.",
        ReasonCode.TransformFailed => "The rewrite failed. The raw transcript is kept.",
        ReasonCode.TransformValidationFailed => "The rewrite dropped something from what you said (a path, number or flag), so it was rejected. The raw transcript is kept.",
        ReasonCode.DailyCapReached => "The daily usage cap was reached, so no rewrite was attempted. The raw transcript is kept.",

        ReasonCode.InsertionFailed => "The text could not be inserted. It is kept in Recent so you can copy it.",
        ReasonCode.InsertionUnconfirmed => "Input was sent, but nothing confirms the destination received the text.",
        ReasonCode.InsertionRefused => "Insertion was refused for this destination. The text is kept so you can copy it.",
        ReasonCode.ClipboardRestoreSkippedRichContent => "The previous clipboard held images, files or rich content, so it was not restored.",
        ReasonCode.ClipboardRestoreSkippedPolicy => "The clipboard policy keeps the dictated text, so the previous clipboard was not restored.",
        ReasonCode.ClipboardRestoreSkippedUnconfirmed => "Insertion was not confirmed, so the dictated text stays on the clipboard.",
        ReasonCode.HeldForReview => "Held for review. Nothing was inserted.",
        ReasonCode.CopiedOnly => "Copied to the clipboard. Nothing was inserted.",

        ReasonCode.Cancelled => "Cancelled.",
        ReasonCode.PersistenceFailed => "Saved state could not be written. Check the logs folder in Diagnostics.",
        ReasonCode.InvalidTransition => "That action is not available in the current state.",
        ReasonCode.AlreadyRunning => "Recording is already running.",
        ReasonCode.TranscriptNotFound => "That transcript is no longer stored.",

        _ => $"Unexpected reason ({(int)code})."
    };

    /// <summary>Short phrase for the HUD. Never carries transcript text.</summary>
    public static string Short(ReasonCode code) => code switch
    {
        ReasonCode.None => "Failed",
        ReasonCode.AudioDeviceUnavailable => "Microphone unavailable",
        ReasonCode.NoSpeechDetected or ReasonCode.AudioTooShort => "No speech",
        ReasonCode.ProviderNotConfigured => "No provider set up",
        ReasonCode.ProviderAuth => "Key rejected",
        ReasonCode.ProviderRateLimited => "Rate limited",
        ReasonCode.ProviderTimeout or ReasonCode.ProviderUnavailable or ReasonCode.ProviderNetwork => "Provider unreachable",
        ReasonCode.TransformFailed or ReasonCode.TransformValidationFailed => "Rewrite failed",
        ReasonCode.DailyCapReached => "Daily cap reached",
        ReasonCode.TargetProtectedField => "Protected field",
        ReasonCode.TargetElevated => "Target is elevated",
        ReasonCode.HighTemplarTookFocus => "Focus is on High Templar",
        >= ReasonCode.TargetWindowChanged and <= ReasonCode.UserSelectedOtherTarget => "Destination changed",
        ReasonCode.InsertionFailed or ReasonCode.InsertionRefused => "Not inserted",
        _ => "Failed"
    };
}

/// <summary>Plain-language compatibility line for a destination. Display only: the decision belongs to InsertionPlanner.</summary>
public static class TargetCompatibility
{
    public static string Describe(TargetInfo target, ClipboardPolicy policy, IEnumerable<AppProfile>? profiles = null)
    {
        if (target.IsHighTemplar) return "High Templar itself is focused. Switch to the destination app to insert.";
        var plan = InsertionPlanner.Plan(target, AppProfiles.Find(target.ProcessName, profiles), policy);
        string how = plan.Strategy switch
        {
            InsertionStrategy.UiaValue => "Inserts directly into the field",
            InsertionStrategy.ClipboardPaste => $"Inserts by paste ({Chord(plan.Chord)})",
            InsertionStrategy.TerminalPaste => $"Inserts by terminal paste ({Chord(plan.Chord)})",
            InsertionStrategy.CopyOnly => "Copy only",
            _ => "Not available"
        };
        return plan.Refused || plan.Strategy == InsertionStrategy.CopyOnly ? $"{how}. {plan.Explanation}" : how + ".";
    }

    static string Chord(PasteChord c) => c switch
    {
        PasteChord.CtrlV => "Ctrl+V",
        PasteChord.CtrlShiftV => "Ctrl+Shift+V",
        PasteChord.ShiftInsert => "Shift+Insert",
        _ => "none"
    };
}

public static class OptionText
{
    public static string Style(RecordingStyle s) => s switch
    {
        RecordingStyle.Tap => "Tap: press once to start, again to stop",
        RecordingStyle.Hold => "Hold: record while the key is held",
        _ => "Hands-free: keep listening across phrases"
    };

    public static string Insert(InsertPreference p) => p switch
    {
        InsertPreference.InsertTransformed => "Insert the rewrite; hold the take if the rewrite fails",
        InsertPreference.InsertRawOnTransformFailure => "Insert the rewrite; fall back to the raw text",
        InsertPreference.HoldForReview => "Never insert automatically; hold for review",
        _ => "Copy to the clipboard only"
    };

    public static string Clipboard(ClipboardPolicy p) => p switch
    {
        ClipboardPolicy.KeepDictatedText => "Keep the dictated text on the clipboard",
        ClipboardPolicy.PreservePreviousText => "Restore the previous text clipboard after a confirmed insert",
        _ => "Copy only; no input is issued"
    };

    public static string Provider(bool offline) => offline ? "Offline engine (whisper.cpp)" : "Groq (cloud)";
}
