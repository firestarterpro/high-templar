using HighTemplar.Windows;
using Xunit;

namespace HighTemplar.Windows.Tests;

public class Pass2bTrayTests
{
    // ---- finding 11

    [Fact]
    public void A_failing_icon_removal_during_teardown_still_ends_the_thread_and_releases_the_window_entry()
    {
        int deleteCalls = 0;
        bool Notify(uint msg, ref TrayIcon.NotifyIconData d)
        {
            if (msg == 2) { Interlocked.Increment(ref deleteCalls); throw new InvalidOperationException("Shell_NotifyIcon marshalling failed"); }
            return true;
        }
        var tray = Pass2WinTrayTests.MakeWith(Notify);
        nint hwnd = tray.Hwnd;
        Assert.True(TrayIcon.IsRegistered(hwnd));
        tray.Dispose();
        Assert.Equal(1, deleteCalls);            // the removal was attempted and threw
        Assert.False(tray.ThreadAlive);          // PostQuitMessage still ran, so the message loop ended
        Assert.False(TrayIcon.IsRegistered(hwnd)); // and the window-to-instance entry was released
    }
}
