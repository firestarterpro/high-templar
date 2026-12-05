using System.Runtime.InteropServices;
using HighTemplar.Windows;
using Xunit;

namespace HighTemplar.Windows.Tests;

public class Pass2WinTrayTests
{
    [DllImport("user32.dll")] static extern nint FindWindowEx(nint parent, nint after, string cls, string? title);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] static extern nint GetDesktopWindow();
    [DllImport("user32.dll")] static extern nint SendMessage(nint hwnd, uint msg, nuint w, nint l);
    [DllImport("user32.dll")] static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] static extern int GetWindowLong(nint hwnd, int index);

    sealed class Recorder
    {
        readonly object gate = new();
        public List<(uint Msg, nint Hwnd, uint Id)> Calls = [];
        public Func<int, bool> Accept = _ => true; // argument: how many NIM_ADD calls came before this one
        public bool Notify(uint msg, ref TrayIcon.NotifyIconData d)
        {
            lock (gate)
            {
                int priorAdds = Calls.Count(c => c.Msg == 0);
                Calls.Add((msg, d.Hwnd, d.Id));
                return msg != 0 || Accept(priorAdds);
            }
        }
        public int Count(uint msg) { lock (gate) return Calls.Count(c => c.Msg == msg); }
    }

    static IReadOnlyList<TrayEntry> Menu() => [];

    static TrayIcon? Make(Recorder r, TimeSpan? retry = null)
    {
        var t = new TrayIcon("test", "does-not-exist.ico", Menu, r.Notify, retry ?? TimeSpan.FromSeconds(30));
        if (t.Hwnd != 0) return t;
        t.Dispose();
        return null; // no desktop in this session (a service or locked-down runner): nothing to test
    }

    [Fact]
    public void The_tray_window_is_a_hidden_top_level_window_so_it_can_receive_broadcasts()
    {
        var rec = new Recorder();
        using var tray = Make(rec); if (tray is null) return;
        Assert.True(IsWindow(tray.Hwnd));
        Assert.Equal(GetDesktopWindow(), GetAncestor(tray.Hwnd, 1 /* GA_PARENT */)); // a message-only window's parent is HWND_MESSAGE
        Assert.Equal(0, FindWindowEx(-3, 0, "HighTemplarTray", null));
        Assert.NotEqual(0, GetWindowLong(tray.Hwnd, -20) & 0x80); // WS_EX_TOOLWINDOW: not in the taskbar or Alt+Tab
        Assert.Equal(0, GetWindowLong(tray.Hwnd, -16) & 0x10000000); // never visible
    }

    [Fact]
    public void TaskbarCreated_adds_the_icon_again_after_an_explorer_restart()
    {
        var rec = new Recorder();
        using var tray = Make(rec); if (tray is null) return;
        Assert.Equal(1, rec.Count(0));
        Assert.NotEqual(0u, TrayIcon.TaskbarCreatedMessage);
        SendMessage(tray.Hwnd, TrayIcon.TaskbarCreatedMessage, 0, 0);
        Assert.Equal(2, rec.Count(0));
        Assert.All(rec.Calls.Where(c => c.Msg == 0), c => Assert.Equal(tray.Hwnd, c.Hwnd));
    }

    [Fact]
    public async Task An_add_that_fails_at_startup_is_retried_until_the_shell_accepts_it_and_then_stops()
    {
        var rec = new Recorder { Accept = prior => prior >= 2 }; // the first two adds are refused
        using var tray = Make(rec, TimeSpan.FromMilliseconds(40)); if (tray is null) return;
        for (int i = 0; i < 100 && rec.Count(0) < 3; i++) await Task.Delay(20);
        Assert.Equal(3, rec.Count(0));
        await Task.Delay(300);
        Assert.Equal(3, rec.Count(0)); // success cancels the timer
    }

    [Fact]
    public void Dispose_removes_the_icon_before_it_returns_and_ends_the_thread()
    {
        for (int i = 0; i < 25; i++) // includes dispose straight after construction
        {
            var rec = new Recorder();
            var tray = Make(rec); if (tray is null) return;
            nint hwnd = tray.Hwnd;
            tray.Dispose();
            Assert.Equal(1, rec.Count(2)); // NIM_DELETE has run
            Assert.False(tray.ThreadAlive);
            Assert.False(IsWindow(hwnd));
            tray.Dispose(); // idempotent
            Assert.Equal(1, rec.Count(2));
        }
    }

    [Fact]
    public void A_second_instance_gets_its_own_callbacks_even_after_the_first_was_disposed()
    {
        const uint callbackMsg = 0x0401, lButtonUp = 0x0202;
        var rec1 = new Recorder(); var rec2 = new Recorder();
        var first = Make(rec1); if (first is null) return;
        int firstOpened = 0, secondOpened = 0;
        first.Opened += () => firstOpened++;
        first.Dispose();
        using var second = Make(rec2); if (second is null) return;
        second.Opened += () => secondOpened++;
        SendMessage(second.Hwnd, callbackMsg, 1, (nint)lButtonUp);
        Assert.Equal(1, secondOpened);
        Assert.Equal(0, firstOpened);
    }

    [Fact]
    public void Two_live_instances_do_not_share_handlers()
    {
        const uint callbackMsg = 0x0401, lButtonUp = 0x0202;
        using var a = Make(new Recorder()); if (a is null) return;
        using var b = Make(new Recorder()); if (b is null) return;
        int aOpened = 0, bOpened = 0;
        a.Opened += () => aOpened++; b.Opened += () => bOpened++;
        SendMessage(b.Hwnd, callbackMsg, 1, (nint)lButtonUp);
        Assert.Equal((0, 1), (aOpened, bOpened));
    }

    [Theory]
    [InlineData((ushort)1, 0, true)]
    [InlineData((ushort)0, 1410, true)]  // ERROR_CLASS_ALREADY_EXISTS: our own earlier registration
    [InlineData((ushort)0, 5, false)]
    public void An_already_registered_window_class_is_not_a_failure(ushort atom, int error, bool expected) =>
        Assert.Equal(expected, TrayIcon.RegistrationSucceeded(atom, error));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WM_NULL_is_posted_to_the_owner_after_the_menu_returns_whether_or_not_something_was_chosen(bool chosen)
    {
        var log = new List<string>();
        int result = TrayIcon.TrackAndPostNull(42, () => { log.Add("track"); return chosen ? 3 : 0; }, (h, m, w, l) => { log.Add($"post {h} {m} {w} {l}"); return true; });
        Assert.Equal(chosen ? 3 : 0, result);
        Assert.Equal(["track", "post 42 0 0 0"], log);
    }

    [Fact]
    public void WM_NULL_is_still_posted_when_tracking_throws()
    {
        bool posted = false;
        Assert.Throws<InvalidOperationException>(() => TrayIcon.TrackAndPostNull(1, () => throw new InvalidOperationException(), (_, _, _, _) => posted = true));
        Assert.True(posted);
    }

    [Fact]
    public void The_chosen_entry_is_the_one_that_was_displayed_not_whatever_a_rebuilt_menu_has_at_that_position()
    {
        IReadOnlyList<TrayEntry> shown = [new(1, "Start dictation", true, "toggle"), new(2, "Cancel", false, "cancel"), new(3, "Quit", true, "quit")];
        Assert.Equal("toggle", TrayIcon.ResolveChosen(shown, 1)!.Command);
        Assert.Equal("quit", TrayIcon.ResolveChosen(shown, 3)!.Command);
        Assert.Null(TrayIcon.ResolveChosen(shown, 2)); // greyed out when shown
        Assert.Null(TrayIcon.ResolveChosen(shown, 0)); // dismissed
        Assert.Null(TrayIcon.ResolveChosen(shown, 9));
    }
}
