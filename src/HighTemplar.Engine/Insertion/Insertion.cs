namespace HighTemplar.Engine;

public enum PasteChord { None, CtrlV, CtrlShiftV, ShiftInsert }
public enum ClipboardAction { None, CopyOnly, KeepDictated, RestorePrevious }

public sealed record InsertionRequest(TargetInfo Target, string Text, ClipboardPolicy Policy, Guid TakeId);

public sealed record InsertionResult(InsertionOutcome Outcome, ReasonCode Reason, InsertionStrategy Strategy, ReasonCode ClipboardReason = ReasonCode.None, string Message = "");

/// <summary>Phase 4 implements this with UI Automation, clipboard and input services. All decisions come from <see cref="InsertionPlanner"/>.</summary>
public interface IInsertionService
{
    Task<InsertionResult> InsertAsync(InsertionRequest request, CancellationToken ct);
    /// <summary>Put text on the clipboard without issuing any input.</summary>
    Task<InsertionResult> CopyAsync(string text, CancellationToken ct);
}

/// <summary>Per-application behavior as data. Small and maintainable: add a row, not a code path.</summary>
public sealed record AppProfile(string ProcessName, TargetClass Class, PasteChord Chord = PasteChord.CtrlV, bool AllowUiaValue = false, string Note = "");

public static class AppProfiles
{
    public static readonly IReadOnlyList<AppProfile> Defaults =
    [
        new("notepad", TargetClass.PlainEditor),
        new("winword", TargetClass.Word),
        new("outlook", TargetClass.OutlookCompose),
        new("msedge", TargetClass.BrowserEditable),
        new("chrome", TargetClass.BrowserEditable),
        new("code", TargetClass.ElectronEditor),
        new("windowsterminal", TargetClass.WindowsTerminal, PasteChord.CtrlShiftV, Note: "Ctrl+V is not the terminal paste chord."),
        new("mintty", TargetClass.LegacyTerminal, PasteChord.ShiftInsert, Note: "Git Bash; Ctrl+V is inappropriate."),
        new("putty", TargetClass.LegacyTerminal, PasteChord.ShiftInsert, Note: "Ctrl+V is inappropriate."),
        new("conhost", TargetClass.LegacyTerminal, PasteChord.CtrlShiftV)
    ];

    public static AppProfile? Find(string processName, IEnumerable<AppProfile>? profiles = null) =>
        (profiles ?? Defaults).FirstOrDefault(p => p.ProcessName.Equals(processName, StringComparison.OrdinalIgnoreCase));
}

public sealed record InsertionPlan(InsertionStrategy Strategy, PasteChord Chord, ReasonCode Reason, bool Refused, string Explanation);

public sealed record ClipboardDecision(ClipboardAction Action, ReasonCode Reason, string Explanation);

public static class InsertionPlanner
{
    /// <summary>
    /// Choose a strategy from capability and profile. Protected fields are always refused. Elevated and unsupported targets
    /// degrade to copy-only with the specific reason so the text stays recoverable.
    /// </summary>
    public static InsertionPlan Plan(TargetInfo target, AppProfile? profile, ClipboardPolicy policy)
    {
        if (target.IsProtectedField)
            return new(InsertionStrategy.None, PasteChord.None, ReasonCode.TargetProtectedField, true, TargetEvaluator.Explain(ReasonCode.TargetProtectedField));
        if (policy == ClipboardPolicy.CopyOnly)
            return new(InsertionStrategy.CopyOnly, PasteChord.None, ReasonCode.CopiedOnly, false, "Copy only: no input is issued.");
        if (target.IsElevated && !target.SelfElevated)
            return new(InsertionStrategy.CopyOnly, PasteChord.None, ReasonCode.TargetElevated, false, TargetEvaluator.Explain(ReasonCode.TargetElevated));
        if (target.ProtectionUnverified)
            return new(InsertionStrategy.CopyOnly, PasteChord.None, ReasonCode.TargetProtectionUnverified, false, TargetEvaluator.Explain(ReasonCode.TargetProtectionUnverified));
        if (!target.Supported)
            return new(InsertionStrategy.CopyOnly, PasteChord.None, ReasonCode.TargetUnsupported, false, TargetEvaluator.Explain(ReasonCode.TargetUnsupported));

        var cls = profile?.Class ?? target.Class;
        if (cls is TargetClass.WindowsTerminal or TargetClass.LegacyTerminal)
            return new(InsertionStrategy.TerminalPaste, profile?.Chord is { } c and not PasteChord.CtrlV and not PasteChord.None ? c : PasteChord.CtrlShiftV,
                ReasonCode.None, false, "Terminal paste chord; Ctrl+V is not used.");
        if (profile?.AllowUiaValue == true && target.SupportsUiaValue)
            return new(InsertionStrategy.UiaValue, PasteChord.None, ReasonCode.None, false, "Writable UI Automation value.");
        if (cls == TargetClass.Unknown && profile is null)
            return new(InsertionStrategy.ClipboardPaste, PasteChord.CtrlV, ReasonCode.None, false, "No profile; generic clipboard paste, unconfirmed unless evidence appears.");
        return new(InsertionStrategy.ClipboardPaste, profile?.Chord ?? PasteChord.CtrlV, ReasonCode.None, false, "Clipboard plus paste.");
    }
}

public static class ClipboardPolicies
{
    /// <summary>
    /// What to do with the clipboard after an attempt. Restoring never relies on a delay: it happens only after a confirmed insertion,
    /// never over images/files/rich content, and the limitation is explained.
    /// </summary>
    public static ClipboardDecision Decide(ClipboardPolicy policy, bool previousHadNonTextContent, InsertionOutcome outcome) => policy switch
    {
        ClipboardPolicy.CopyOnly => new(ClipboardAction.CopyOnly, ReasonCode.None, "Dictated text copied; no input issued."),
        ClipboardPolicy.KeepDictatedText => new(ClipboardAction.KeepDictated, ReasonCode.None,
            "Dictated text stays on the clipboard. It is marked to stay out of Windows clipboard history (Win+V) and the cloud clipboard."),
        _ when previousHadNonTextContent => new(ClipboardAction.KeepDictated, ReasonCode.ClipboardRestoreSkippedRichContent,
            "The previous clipboard held images, files or rich content that cannot be restored safely, so dictated text was kept."),
        _ when outcome != InsertionOutcome.Confirmed => new(ClipboardAction.KeepDictated, ReasonCode.ClipboardRestoreSkippedUnconfirmed,
            "Insertion was not confirmed, so the dictated text stays on the clipboard for recovery."),
        _ => new(ClipboardAction.RestorePrevious, ReasonCode.None, "Previous text clipboard restored after confirmed insertion.")
    };
}
