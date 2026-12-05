using HighTemplar.Engine;

namespace HighTemplar.Windows;

/// <summary>Pure checks over window class and style so they can be unit tested without Windows.</summary>
public static class ControlHeuristics
{
    public static bool IsPasswordEdit(string className, long style) =>
        className.Equals("Edit", StringComparison.OrdinalIgnoreCase) && (style & Native.EsPassword) != 0;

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
