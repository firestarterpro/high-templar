using HighTemplar.Engine;

namespace HighTemplar.Windows.Targets;

/// <summary>Maps process name and window class to an <see cref="AppProfile"/>. Data first, class heuristics only for terminals.</summary>
public static class ProfileMatcher
{
    /// <summary>Defaults plus rows the engine does not list. Entries marked unverified have not been exercised live.</summary>
    public static readonly IReadOnlyList<AppProfile> Extras =
    [
        new("openconsole", TargetClass.WindowsTerminal, PasteChord.CtrlShiftV, Note: "Console host used by Windows Terminal; unverified live."),
        new("code - insiders", TargetClass.ElectronEditor, Note: "Unverified live."),
        new("code-insiders", TargetClass.ElectronEditor, Note: "Unverified live.")
    ];

    public static IReadOnlyList<AppProfile> Combined { get; } = [.. AppProfiles.Defaults, .. Extras];

    public static string NormalizeProcessName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        name = name.Trim().ToLowerInvariant();
        return name.EndsWith(".exe", StringComparison.Ordinal) ? name[..^4] : name;
    }

    public static AppProfile? Match(string? processName, string? windowClass, IEnumerable<AppProfile>? profiles = null)
    {
        var list = profiles ?? Combined;
        string name = NormalizeProcessName(processName);
        if (name.Length > 0 && AppProfiles.Find(name, list) is { } byName) return byName;

        // Class heuristics for hosts whose process name is generic or renamed.
        return windowClass switch
        {
            "CASCADIA_HOSTING_WINDOW_CLASS" => new AppProfile(name, TargetClass.WindowsTerminal, PasteChord.CtrlShiftV, Note: "Matched by window class."),
            "mintty" => new AppProfile(name, TargetClass.LegacyTerminal, PasteChord.ShiftInsert, Note: "Matched by window class."),
            "PuTTY" => new AppProfile(name, TargetClass.LegacyTerminal, PasteChord.ShiftInsert, Note: "Matched by window class."),
            "ConsoleWindowClass" => new AppProfile(name, TargetClass.LegacyTerminal, PasteChord.CtrlShiftV, Note: "Matched by window class."),
            _ => null
        };
    }

    /// <summary>Shell surfaces that are never insertion targets.</summary>
    public static bool IsUnsupportedShellWindow(string? windowClass) =>
        windowClass is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "XamlExplorerHostIslandWindow" or "LockScreenControllerProxyWindow";
}
