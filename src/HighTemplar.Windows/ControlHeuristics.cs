namespace HighTemplar.Windows;

/// <summary>Pure checks over window class and style so they can be unit tested without Windows.</summary>
public static class ControlHeuristics
{
    public static bool IsPasswordEdit(string className, long style) =>
        className.Equals("Edit", StringComparison.OrdinalIgnoreCase) && (style & Native.EsPassword) != 0;
}
