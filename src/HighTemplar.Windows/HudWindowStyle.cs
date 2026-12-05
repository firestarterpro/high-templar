namespace HighTemplar.Windows;

/// <summary>Makes a window non-activating and hidden from Alt+Tab so the HUD never steals focus from the dictation target.</summary>
public static class HudWindowStyle
{
    public static void Apply(nint hwnd)
    {
        nint ex = Native.GetWindowLongPtr(hwnd, Native.GwlExStyle);
        Native.SetWindowLongPtr(hwnd, Native.GwlExStyle, ex | Native.WsExNoActivate | Native.WsExToolWindow);
    }
}
