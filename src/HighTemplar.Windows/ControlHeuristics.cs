using HighTemplar.Engine;

namespace HighTemplar.Windows;

/// <summary>Pure checks over window class and style so they can be unit tested without Windows.</summary>
public static class ControlHeuristics
{
    public static bool IsPasswordEdit(string className, long style) =>
        className.Equals("Edit", StringComparison.OrdinalIgnoreCase) && (style & Native.EsPassword) != 0;

    /// <summary>
    /// Combines the Win32 password-style check with UI Automation evidence. Win32 alone cannot see a password box in a browser, an
    /// Electron app or a WinUI window, so when UI Automation could not answer for one of those the destination is "unverified", which
    /// the insertion planner treats as copy-only. Evidence that the field is NOT a password field (Known) always wins over the guess.
    /// </summary>
    public static (bool Protected, bool Unverified) ResolveProtection(TargetClass cls, bool win32Password, bool hasFocusedControl, UiaEvidence? uia, bool uiaApplicable)
    {
        if (win32Password || uia is { Known: true, IsPassword: true }) return (true, false);
        if (uia is { Known: true } || !uiaApplicable) return (false, false);
        bool webLike = cls is TargetClass.BrowserEditable or TargetClass.ElectronEditor || (cls == TargetClass.Unknown && !hasFocusedControl);
        return (false, webLike);
    }

    /// <summary>
    /// Fallback target class from the top-level window class when no app profile matches the process (for example a console host
    /// started by an unlisted shell). Terminals matter most: Ctrl+V is the wrong paste chord there.
    /// </summary>
    public static TargetClass ClassifyWindow(string className) => className switch
    {
        "CASCADIA_HOSTING_WINDOW_CLASS" => TargetClass.WindowsTerminal,
        "ConsoleWindowClass" or "PseudoConsoleWindow" or "mintty" or "PuTTY" => TargetClass.LegacyTerminal,
        "Notepad" => TargetClass.PlainEditor,
        "OpusApp" => TargetClass.Word,
        "Chrome_WidgetWin_1" => TargetClass.ElectronEditor,
        "MozillaWindowClass" => TargetClass.BrowserEditable,
        _ => TargetClass.Unknown
    };
}
