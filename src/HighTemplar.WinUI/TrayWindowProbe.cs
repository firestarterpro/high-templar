using System.Runtime.InteropServices;

namespace HighTemplar.WinUI;

/// <summary>
/// Whether this process owns a live tray window. <c>TrayIcon</c> swallows a creation failure and returns normally, and does not expose a
/// public flag, so the host checks for the window itself (the class name is the one <c>TrayIcon</c> registers). The decision that follows is
/// <c>TrayViewModel.ApplyTrayOutcome</c>, which is unit tested.
/// </summary>
static class TrayWindowProbe
{
    const string TrayClassName = "HighTemplarTray";

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint FindWindowEx(nint parent, nint after, string? className, string? title);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    public static bool Exists()
    {
        uint self = (uint)Environment.ProcessId;
        nint h = 0;
        while ((h = FindWindowEx(0, h, TrayClassName, null)) != 0)
        {
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == self) return true;
        }
        return false;
    }
}
