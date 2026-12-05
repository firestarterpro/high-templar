using HighTemplar.Engine;

namespace HighTemplar.Windows;

/// <summary>Pure checks over window class and style so they can be unit tested without Windows.</summary>
public static class ControlHeuristics
{
    public static bool IsPasswordEdit(string className, long style) =>
        className.Equals("Edit", StringComparison.OrdinalIgnoreCase) && (style & Native.EsPassword) != 0;

    /// <summary>
    /// Combines the Win32 password-style check with UI Automation evidence. Win32 alone cannot see a password box in a browser, an
    /// Electron app, a WinUI window or a custom-drawn toolkit, so when UI Automation could not answer for one of those the destination
    /// is "unverified", which the insertion planner treats as copy-only. Only classes known to be classic Win32 hosts (their password
    /// boxes ARE detected by style) keep the benefit of the doubt. KNOWN LIMITATIONS (deliberately unchanged, see the repair notes): the
    /// classic-host exemption is per process profile, not per focused control, so a WebView2 or modern sign-in box hosted inside such a
    /// process is not detected when UIA gives no answer; and a capture made while High Templar itself is in front never reads UIA
    /// (uiaApplicable is false), so it is neither protected nor unverified. A web-like window whose focused element is a generic container
    /// (Pane, Group, ...) is unverified too: the real edit control is not exposed yet, so "IsPassword = false" says nothing.
    /// </summary>
    public static (bool Protected, bool Unverified) ResolveProtection(TargetClass cls, bool win32Password, bool hasFocusedControl, UiaEvidence? uia, bool uiaApplicable)
    {
        if (win32Password || uia is { Known: true, IsPassword: true }) return (true, false);
        if (!uiaApplicable) return (false, false);
        bool webLike = cls is TargetClass.BrowserEditable or TargetClass.ElectronEditor || (cls == TargetClass.Unknown);
        if (uia is { Known: true }) return (false, webLike && !IsEditLike(uia.ControlType));
        return (false, !IsClassicWin32Host(cls) && (webLike || !hasFocusedControl));
    }

    /// <summary>Control types that can be a text field. A password box in a web page or WinUI window always reports Edit.</summary>
    public static bool IsEditLike(string controlType) => controlType is "Edit" or "ComboBox" or "Document";

    static bool IsClassicWin32Host(TargetClass cls) =>
        cls is TargetClass.PlainEditor or TargetClass.Word or TargetClass.OutlookCompose or TargetClass.WindowsTerminal or TargetClass.LegacyTerminal;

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
