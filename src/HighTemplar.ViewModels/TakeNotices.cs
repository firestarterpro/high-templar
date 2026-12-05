using HighTemplar.Engine;

namespace HighTemplar.ViewModels;

/// <summary>
/// One plain sentence for every take that did not end in a paste, so a failure is never silent. Returns null for a take that
/// needs no message. Texts name the next step; they never include transcript text, keys or app names.
/// </summary>
public static class TakeNotices
{
    public static string? Describe(TakeResult take) => take.Outcome switch
    {
        TakeOutcome.Inserted => null,
        TakeOutcome.Cancelled => null,
        TakeOutcome.InsertionUnconfirmed when take.Reason == ReasonCode.ClipboardRestored => "Pasted. Windows can't confirm it landed; your previous clipboard was put back. Use Insert again if it did not.",
        TakeOutcome.InsertionUnconfirmed => "Pasted. Windows can't confirm it landed; the text is also on the clipboard (Ctrl+V).",
        TakeOutcome.CopiedOnly => "Copied to the clipboard only. Press Ctrl+V where you want it.",
        TakeOutcome.Held => HeldMessage(take.Reason == ReasonCode.TransformFailed && take.Transcript?.TransformReason == ReasonCode.ProviderLimitReached ? ReasonCode.ProviderLimitReached : take.Reason),
        TakeOutcome.NothingToInsert => NothingMessage(take.Reason),
        _ => FailedMessage(take.Reason)
    };

    /// <summary>A session that ended without producing any take (silence, idle stop, lost microphone). Null when nothing needs saying.</summary>
    public static string? Describe(SessionResult session) =>
        session.Takes.Count > 0 ? null : session.EndReason switch
        {
            ReasonCode.NoSpeechDetected => NothingMessage(ReasonCode.NoSpeechDetected),
            ReasonCode.IdleStopped => "Stopped after a long silence. Nothing was heard.",
            ReasonCode.AudioDeviceUnavailable => FailedMessage(ReasonCode.AudioDeviceUnavailable),
            _ => null
        };

    /// <summary>
    /// Why a start was refused (the session never began, so no take or session result will arrive). Null when nothing needs saying
    /// (a plain cancel). Fixed texts only: nothing from the exception that caused it.
    /// </summary>
    public static string? DescribeStartFailure(ReasonCode reason) => reason switch
    {
        ReasonCode.None or ReasonCode.Cancelled => null,
        ReasonCode.AudioDeviceUnavailable => "No microphone could be opened. Check that one is connected and that Windows allows desktop apps to use it.",
        ReasonCode.AlreadyRunning => "Dictation is already running. If hold-to-talk started it, release the key to stop.",
        _ => $"Dictation could not start ({reason}). Open Diagnostics for details."
    };

    /// <summary>High Templar's own pre-call limit (a plain sentence; no window names, numbers or text).</summary>
    const string LimitMessage = "High Templar paused to stay under the Groq plan limit, so nothing was sent. Try again in a minute, or turn on offline transcription.";

    static string FailedMessage(ReasonCode reason) => reason switch
    {
        ReasonCode.ProviderNotConfigured => "No Groq key is set. Open Settings, paste your key and Save, or turn on offline transcription.",
        ReasonCode.ProviderAuth => "Groq rejected the key. Open Settings and paste a valid key.",
        ReasonCode.DailyCapReached => "Today's audio cap is reached. Raise it in Settings or turn on offline transcription.",
        ReasonCode.ProviderRateLimited => "Groq's limit was reached. Try again in a minute.",
        ReasonCode.ProviderLimitReached => LimitMessage,
        ReasonCode.ProviderTimeout or ReasonCode.ProviderNetwork or ReasonCode.ProviderUnavailable => "Could not reach Groq. Check the connection and try again.",
        ReasonCode.OfflineEngineMissing or ReasonCode.OfflineEngineFailed => "Offline transcription is not working. Check the Offline folder.",
        ReasonCode.AudioDeviceUnavailable => "No microphone could be opened.",
        ReasonCode.PersistenceFailed => "The transcript could not be saved.",
        ReasonCode.InsertionFailed => "The text could not be placed. It was not lost: use Recovery to copy it.",
        _ => $"Dictation failed ({reason}). Open Diagnostics for details."
    };

    static string HeldMessage(ReasonCode reason) => reason switch
    {
        ReasonCode.HighTemplarTookFocus => "High Templar had focus, so nothing was pasted. The text is on the clipboard.",
        ReasonCode.TargetWindowChanged => "You switched windows before the text was ready. It is on the clipboard.",
        ReasonCode.TargetControlChanged => "The text box changed before the text was ready. It is on the clipboard.",
        ReasonCode.TargetClosed => "The destination window closed. The text is on the clipboard.",
        ReasonCode.TargetElevated => "The destination runs as administrator, so Windows blocks pasting. The text is on the clipboard.",
        ReasonCode.TargetProtectedField => "That is a password field. Nothing was pasted.",
        ReasonCode.HeldForReview => "Held for review. Open Recovery to insert it.",
        ReasonCode.TransformFailed => "The rewrite failed, so the take was held. Open Recovery to insert the raw text.",
        ReasonCode.ProviderLimitReached => "The rewrite was skipped to stay under the Groq plan limit, so the take was held. Open Recovery to insert the raw text.",
        _ => $"Held ({reason}). The text is saved; open Recovery."
    };

    static string NothingMessage(ReasonCode reason) => reason switch
    {
        ReasonCode.AudioTooShort => "That was too short to transcribe.",
        ReasonCode.NoSpeechDetected => "No speech was heard. Check the microphone.",
        ReasonCode.EmptyTranscript or ReasonCode.PunctuationOnly => "Nothing intelligible was heard.",
        _ => $"Nothing to insert ({reason})."
    };
}
