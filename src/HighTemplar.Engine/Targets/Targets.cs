using System.Text.Json;
using System.Text.Json.Serialization;

namespace HighTemplar.Engine;

[Flags]
public enum TargetCapabilities { None = 0, UiaValueWritable = 1, AcceptsPaste = 2, IsTerminal = 4, IsRichText = 8 }

/// <summary>Evidence about a destination, produced by the Windows layer (Phase 4).</summary>
public sealed record TargetSnapshot(
    long WindowHandle,
    int ProcessId,
    string ProcessName,
    string? ControlId,
    bool WindowExists = true,
    bool IsElevatedAboveUs = false,
    bool IsProtectedField = false,
    bool IsHighTemplarWindow = false,
    bool? IsEditable = null,
    TargetCapabilities Capabilities = TargetCapabilities.AcceptsPaste)
{
    public string CapabilityClass =>
        IsProtectedField ? "protected" : IsElevatedAboveUs ? "elevated" :
        Capabilities.HasFlag(TargetCapabilities.IsTerminal) ? "terminal" :
        Capabilities.HasFlag(TargetCapabilities.UiaValueWritable) ? "uia-value" :
        Capabilities.HasFlag(TargetCapabilities.AcceptsPaste) ? "paste" : "none";
}

public interface ITargetTracker
{
    /// <summary>Snapshot of the current foreground destination (window, process, integrity, control evidence).</summary>
    Task<TargetSnapshot> CaptureAsync(CancellationToken ct);
}

public static class TargetEvaluator
{
    /// <summary>Returns the single most specific reason the destination is not safe, or None.</summary>
    public static ReasonCode Evaluate(TargetSnapshot start, TargetSnapshot now, bool userSelectedOtherTarget = false)
    {
        if (now.IsProtectedField || start.IsProtectedField) return ReasonCode.ProtectedField;
        if (userSelectedOtherTarget) return ReasonCode.UserSelectedOtherTarget;
        if (!now.WindowExists) return ReasonCode.TargetClosed;
        if (now.IsHighTemplarWindow) return ReasonCode.HighTemplarTookFocus;
        if (now.IsElevatedAboveUs || start.IsElevatedAboveUs) return ReasonCode.TargetElevated;
        if (now.WindowHandle != start.WindowHandle || now.ProcessId != start.ProcessId) return ReasonCode.TargetWindowChanged;
        if (start.ControlId is not null && now.ControlId is not null && start.ControlId != now.ControlId)
            return ReasonCode.EditableControlChanged;
        if (now.IsEditable == false) return ReasonCode.UnsupportedTarget;
        return ReasonCode.None;
    }
}

/// <summary>Data-driven per-application behavior. Loadable from JSON.</summary>
public sealed record AppProfile(
    string Id,
    string DisplayName,
    string[] ProcessNames,
    InsertionStrategy[] Preferred,
    PasteGesture Gesture = PasteGesture.CtrlV,
    bool AllowUiaValueWrite = false,
    bool ClipboardRestoreSafe = true);

public static class AppProfiles
{
    public static AppProfile Default { get; } = new("default", "Other applications", [],
        [InsertionStrategy.ClipboardPaste, InsertionStrategy.CopyOnly]);

    /// <summary>Elevated targets: Windows (UIPI) blocks our input, so only copy is honest.</summary>
    public static AppProfile Elevated { get; } = new("elevated", "Elevated application", [], [InsertionStrategy.CopyOnly]);

    public static IReadOnlyList<AppProfile> Builtin { get; } =
    [
        new("notepad", "Notepad", ["notepad"], [InsertionStrategy.ClipboardPaste, InsertionStrategy.CopyOnly]),
        new("word", "Microsoft Word", ["winword"], [InsertionStrategy.ClipboardPaste, InsertionStrategy.CopyOnly]),
        new("outlook", "Outlook compose", ["outlook", "olk"], [InsertionStrategy.ClipboardPaste, InsertionStrategy.CopyOnly]),
        new("browser", "Edge and Chrome", ["msedge", "chrome"], [InsertionStrategy.ClipboardPaste, InsertionStrategy.CopyOnly]),
        new("electron-editor", "VS Code and Electron editors", ["code", "code - insiders", "cursor"], [InsertionStrategy.ClipboardPaste, InsertionStrategy.CopyOnly]),
        new("windows-terminal", "Windows Terminal", ["windowsterminal", "wt"],
            [InsertionStrategy.TerminalPaste, InsertionStrategy.CopyOnly], PasteGesture.CtrlShiftV, ClipboardRestoreSafe: true),
        new("mintty", "Git Bash and mintty terminals", ["mintty", "putty", "bash"],
            [InsertionStrategy.TerminalPaste, InsertionStrategy.CopyOnly], PasteGesture.ShiftInsert),
        new("uia-friendly", "Simple UIA text boxes", ["mspaint-uia-sample"], [InsertionStrategy.UiaValueWrite, InsertionStrategy.ClipboardPaste, InsertionStrategy.CopyOnly], AllowUiaValueWrite: true),
        Elevated
    ];

    public static AppProfile Match(string processName, IEnumerable<AppProfile>? catalog = null)
    {
        string p = processName.Trim().ToLowerInvariant();
        if (p.EndsWith(".exe")) p = p[..^4];
        foreach (var profile in catalog ?? Builtin)
            if (profile.ProcessNames.Any(n => n.Equals(p, StringComparison.OrdinalIgnoreCase))) return profile;
        return Default;
    }

    static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() }, WriteIndented = true };
    public static string ToJson(IEnumerable<AppProfile> profiles) => JsonSerializer.Serialize(profiles, Json);
    public static IReadOnlyList<AppProfile> FromJson(string json) => JsonSerializer.Deserialize<List<AppProfile>>(json, Json) ?? [];
}

public sealed record InsertionPlan(InsertionStrategy Strategy, ReasonCode Reason, AppProfile Profile, PasteGesture Gesture)
{
    public bool IssuesInput => Strategy is InsertionStrategy.UiaValueWrite or InsertionStrategy.ClipboardPaste or InsertionStrategy.TerminalPaste;
}

public static class PasswordGuard
{
    /// <summary>True when insertion into this target must be refused.</summary>
    public static bool IsRefused(TargetSnapshot t) => t.IsProtectedField;
}

public static class StrategySelector
{
    public static InsertionPlan Select(TargetSnapshot target, ClipboardPolicy policy, IEnumerable<AppProfile>? catalog = null)
    {
        if (PasswordGuard.IsRefused(target))
            return new(InsertionStrategy.Refused, ReasonCode.ProtectedField, AppProfiles.Default, PasteGesture.CtrlV);
        if (target.IsElevatedAboveUs)
            return new(InsertionStrategy.CopyOnly, ReasonCode.TargetElevated, AppProfiles.Elevated, PasteGesture.CtrlV);
        var profile = AppProfiles.Match(target.ProcessName, catalog);
        if (policy == ClipboardPolicy.CopyOnly)
            return new(InsertionStrategy.CopyOnly, ReasonCode.None, profile, profile.Gesture);
        if (target.IsEditable == false)
            return new(InsertionStrategy.CopyOnly, ReasonCode.UnsupportedTarget, profile, profile.Gesture);

        foreach (var s in profile.Preferred)
        {
            bool ok = s switch
            {
                InsertionStrategy.UiaValueWrite => profile.AllowUiaValueWrite && target.Capabilities.HasFlag(TargetCapabilities.UiaValueWritable)
                                                   && !target.Capabilities.HasFlag(TargetCapabilities.IsRichText),
                InsertionStrategy.ClipboardPaste => target.Capabilities.HasFlag(TargetCapabilities.AcceptsPaste)
                                                    && !target.Capabilities.HasFlag(TargetCapabilities.IsTerminal),
                InsertionStrategy.TerminalPaste => target.Capabilities.HasFlag(TargetCapabilities.IsTerminal) || profile.Id is "windows-terminal" or "mintty",
                InsertionStrategy.CopyOnly => true,
                _ => false
            };
            if (ok)
                return new(s, s == InsertionStrategy.CopyOnly ? ReasonCode.UnsupportedTarget : ReasonCode.None, profile, profile.Gesture);
        }
        return new(InsertionStrategy.Manual, ReasonCode.NoInsertionStrategy, profile, profile.Gesture);
    }
}

public sealed record InsertionRequest(string Text, InsertionPlan Plan, TargetSnapshot Target);
public sealed record InsertionResult(InsertionConfirmation Confirmation, ReasonCode Reason, string Message, InsertionStrategy Used);

public interface IInsertionService
{
    /// <summary>
    /// Perform the plan's input. For clipboard and terminal strategies the pipeline has already placed the text on
    /// the clipboard. Must only report Confirmed when the text was observed in the target (not merely queued).
    /// </summary>
    Task<InsertionResult> InsertAsync(InsertionRequest request, CancellationToken ct);
}
