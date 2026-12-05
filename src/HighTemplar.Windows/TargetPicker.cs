namespace HighTemplar.Windows;

/// <summary>One top-level window as seen while walking the Z-order from the front.</summary>
public sealed record WindowCandidate(nint Handle, int ProcessId, string ClassName, string Title, bool Visible, bool Minimized, bool Cloaked, bool ToolWindow);

/// <summary>
/// Picks the app the user was in before High Templar took the foreground (a click on Start, or the hotkey while the Command Center
/// was in front). Pure, so it is unit tested. Skips High Templar's own windows, invisible, minimized, cloaked, tool and shell windows.
/// </summary>
public static class TargetPicker
{
    static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW", "Windows.UI.Core.CoreWindow", "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland", "XamlExplorerHostIslandWindow"
    };

    /// <param name="frontToBack">Top-level windows in Z-order, front first.</param>
    public static WindowCandidate? PickPrevious(IEnumerable<WindowCandidate> frontToBack, int ownProcessId) =>
        frontToBack.FirstOrDefault(w =>
            w.ProcessId != ownProcessId && w.Handle != 0 && w.Visible && !w.Minimized && !w.Cloaked && !w.ToolWindow
            && w.Title.Length > 0 && !ShellClasses.Contains(w.ClassName));
}
