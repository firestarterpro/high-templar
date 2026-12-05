namespace HighTemplar.Engine;

/// <summary>Evidence about a destination. Used both for the captured destination and for a later observation.</summary>
public sealed record TargetInfo
{
    public long WindowHandle { get; init; }
    public int ProcessId { get; init; }
    /// <summary>Executable name without path, lower case (matching key for <see cref="AppProfile"/>). Not written to diagnostics.</summary>
    public string ProcessName { get; init; } = "";
    /// <summary>Foreground window title. Evidence for the user and the recovery screen only: never written to diagnostics.</summary>
    public string WindowTitle { get; init; } = "";
    public string AppLabel { get; init; } = "";
    /// <summary>Opaque id of the focused editable control when evidence exists, else empty.</summary>
    public string ControlKey { get; init; } = "";
    public TargetClass Class { get; init; } = TargetClass.Unknown;
    public bool WindowExists { get; init; } = true;
    public bool IsElevated { get; init; }
    public bool SelfElevated { get; init; }
    public bool IsProtectedField { get; init; }
    /// <summary>The destination could be a password field (a browser or Electron control) but UI Automation could not say. Treated as not safe to type into.</summary>
    public bool ProtectionUnverified { get; init; }
    public bool SupportsUiaValue { get; init; }
    public bool IsHighTemplar { get; init; }
    public bool UserSelectedOther { get; init; }
    public bool Supported { get; init; } = true;
}

public interface ITargetService
{
    /// <summary>Capture the intended destination at dictation start.</summary>
    Task<TargetInfo> CaptureAsync(CancellationToken ct);
    /// <summary>Observe the current foreground destination relative to the captured one.</summary>
    Task<TargetInfo> ObserveAsync(TargetInfo captured, CancellationToken ct);
}

/// <summary>Maps captured-versus-current evidence to one of the eight distinct target reasons. Never collapses them.</summary>
public static class TargetEvaluator
{
    public static ReasonCode Evaluate(TargetInfo captured, TargetInfo current)
    {
        // Protection wins over every other condition, including a closed window: a captured password field whose dialog has since closed
        // (or whose observation failed) is still a protected destination, and must be reported and masked as one.
        if (current.IsProtectedField || captured.IsProtectedField) return ReasonCode.TargetProtectedField;
        if (!current.WindowExists) return ReasonCode.TargetClosed;
        if (current.IsHighTemplar) return ReasonCode.HighTemplarTookFocus;
        if (current.UserSelectedOther) return ReasonCode.UserSelectedOtherTarget;
        if (current.IsElevated && !current.SelfElevated) return ReasonCode.TargetElevated;
        if (current.ProtectionUnverified) return ReasonCode.TargetProtectionUnverified;
        if (!current.Supported) return ReasonCode.TargetUnsupported;
        if (current.WindowHandle != captured.WindowHandle || current.ProcessId != captured.ProcessId) return ReasonCode.TargetWindowChanged;
        if (captured.ControlKey.Length > 0 && current.ControlKey.Length > 0 && captured.ControlKey != current.ControlKey)
            return ReasonCode.TargetControlChanged;
        return ReasonCode.None;
    }

    /// <summary>Conditions where no keystrokes are sent but the text stays recoverable on the clipboard (copy-only), instead of being held.</summary>
    public static bool IsDegradable(ReasonCode reason) => reason is ReasonCode.TargetElevated or ReasonCode.TargetUnsupported or ReasonCode.TargetProtectionUnverified;

    public static string Explain(ReasonCode reason) => reason switch
    {
        ReasonCode.None => "Destination unchanged.",
        ReasonCode.TargetWindowChanged => "The destination window changed since dictation started.",
        ReasonCode.TargetControlChanged => "The focused text control changed inside the destination window.",
        ReasonCode.TargetClosed => "The destination window was closed.",
        ReasonCode.TargetElevated => "The destination runs with higher privileges, so Windows blocks input from High Templar.",
        ReasonCode.TargetProtectedField => "The destination is a password or protected field. Nothing is inserted there.",
        ReasonCode.HighTemplarTookFocus => "High Templar itself has focus. Nothing is inserted until a destination is chosen.",
        ReasonCode.TargetUnsupported => "This kind of destination is not supported for insertion.",
        ReasonCode.TargetProtectionUnverified => "Windows could not confirm that this field is not a password field, so nothing was typed. The text is on the clipboard.",
        ReasonCode.UserSelectedOtherTarget => "You chose a different destination than the one dictation started in.",
        _ => reason.ToString()
    };
}
