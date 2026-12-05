using HighTemplar.Windows.Native;

namespace HighTemplar.Windows.Shell;

/// <summary>
/// Makes an HWND passive: never takes activation, hidden from Alt+Tab, always on top, shown without stealing focus.
/// The host (WinUI) passes the window handle of its HUD.
/// </summary>
public static class NonActivatingWindow
{
    public const long RequiredExStyle = Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TOPMOST;

    /// <summary>Pure: the extended style after applying the passive flags. Other bits are preserved.</summary>
    public static long ComputeExStyle(long current) => current | RequiredExStyle;

    public static bool IsApplied(long exStyle) => (exStyle & RequiredExStyle) == RequiredExStyle;

    public static void Apply(nint hwnd)
    {
        if (hwnd == 0) throw new ArgumentException("A window handle is required.", nameof(hwnd));
        long current = Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE);
        Win32.SetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE, (nint)ComputeExStyle(current));
        Win32.SetWindowPos(hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0,
            Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_FRAMECHANGED);
    }

    /// <summary>Apply the passive style (idempotent) and show without activation.</summary>
    public static void ShowNoActivate(nint hwnd)
    {
        Apply(hwnd);
        Win32.ShowWindow(hwnd, Win32.SW_SHOWNOACTIVATE);
    }

    public static void Hide(nint hwnd) => Win32.ShowWindow(hwnd, Win32.SW_HIDE);

    public static bool IsApplied(nint hwnd) => IsApplied(Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE));
}
