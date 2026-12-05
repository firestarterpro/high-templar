using System.Runtime.InteropServices;
using System.Text;

namespace HighTemplar.Windows;

public sealed record TrayEntry(int Id, string Title, bool Enabled);

/// <summary>
/// Notification-area icon on its own message-window thread. Left click raises <see cref="Opened"/>, right click shows the menu
/// returned by <c>buildMenu</c> and raises <see cref="CommandChosen"/> with the chosen entry id. Compile-checked only: a live check
/// on Windows (icon appears, menu works, icon disappears on exit) belongs to Phase 7.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    const uint WmUser = 0x0400, CallbackMsg = WmUser + 1, NimAdd = 0, NimDelete = 2, NifMessage = 1, NifIcon = 2, NifTip = 4;
    const uint WmLButtonUp = 0x0202, WmRButtonUp = 0x0205, WmDestroy = 0x0002, WmClose = 0x0010;
    const uint MfString = 0, MfGrayed = 1, TpmReturnCmd = 0x100, TpmRightButton = 2, ImageIcon = 1, LrLoadFromFile = 0x10;

    delegate nint WndProc(nint hwnd, uint msg, nuint w, nint l);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WndClass { public uint Size, Style; public nint Proc; public int ClsExtra, WndExtra; public nint Inst, Icon, Cursor, Bg; public string? Menu, Class; public nint IconSm; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NotifyIconData
    {
        public uint Size; public nint Hwnd; public uint Id, Flags, CallbackMessage; public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint TimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags; public Guid Item; public nint BalloonIcon;
    }
    [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassEx(ref WndClass c);
    [DllImport("user32.dll")] static extern nint DefWindowProc(nint h, uint m, nuint w, nint l);
    [DllImport("user32.dll")] static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool AppendMenu(nint menu, uint flags, nuint id, string text);
    [DllImport("user32.dll")] static extern int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint rect);
    [DllImport("user32.dll")] static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] static extern nint DispatchMessage(ref Native.Msg m);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref Native.Msg m);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint LoadImage(nint inst, string name, uint type, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern nint LoadIcon(nint inst, nint name);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIcon(uint msg, ref NotifyIconData data);

    readonly string tip, iconPath;
    readonly Func<IReadOnlyList<TrayEntry>> buildMenu;
    readonly Thread thread;
    readonly WndProc proc;
    uint threadId;
    nint hwnd;

    public event Action? Opened;
    public event Action<int>? CommandChosen;

    public TrayIcon(string tip, string iconPath, Func<IReadOnlyList<TrayEntry>> buildMenu)
    {
        this.tip = tip; this.iconPath = iconPath; this.buildMenu = buildMenu;
        proc = Handle;
        thread = new(Run) { IsBackground = true, Name = "HighTemplar.Tray" };
        thread.Start();
    }

    void Run()
    {
        threadId = Native.GetCurrentThreadId();
        var cls = new WndClass { Size = (uint)Marshal.SizeOf<WndClass>(), Proc = Marshal.GetFunctionPointerForDelegate(proc), Class = "HighTemplarTray" };
        RegisterClassEx(ref cls);
        hwnd = Native.CreateWindowEx(0, "HighTemplarTray", "HighTemplarTray", 0, 0, 0, 0, 0, Native.HwndMessage, 0, 0, 0);
        if (hwnd == 0) return;
        nint icon = File.Exists(iconPath) ? LoadImage(0, iconPath, ImageIcon, 16, 16, LrLoadFromFile) : 0;
        if (icon == 0) icon = LoadIcon(0, 32512); // IDI_APPLICATION
        var data = Data(icon);
        Shell_NotifyIcon(NimAdd, ref data);
        while (Native.GetMessage(out var msg, 0, 0, 0) > 0) { TranslateMessage(ref msg); DispatchMessage(ref msg); }
        var del = Data(0);
        Shell_NotifyIcon(NimDelete, ref del);
        Native.DestroyWindow(hwnd);
    }

    NotifyIconData Data(nint icon) => new()
    {
        Size = (uint)Marshal.SizeOf<NotifyIconData>(), Hwnd = hwnd, Id = 1, Flags = NifMessage | NifIcon | NifTip,
        CallbackMessage = CallbackMsg, Icon = icon, Tip = tip.Length > 127 ? tip[..127] : tip, Info = "", InfoTitle = ""
    };

    nint Handle(nint h, uint msg, nuint w, nint l)
    {
        if (msg == CallbackMsg)
        {
            uint ev = (uint)(l & 0xFFFF);
            if (ev == WmLButtonUp) Opened?.Invoke();
            else if (ev == WmRButtonUp) ShowMenu(h);
            return 0;
        }
        return DefWindowProc(h, msg, w, l);
    }

    void ShowMenu(nint owner)
    {
        var entries = buildMenu();
        nint menu = CreatePopupMenu();
        foreach (var e in entries) AppendMenu(menu, MfString | (e.Enabled ? 0u : MfGrayed), (nuint)e.Id, e.Title);
        GetCursorPos(out var p);
        SetForegroundWindow(owner); // required so the menu closes when the user clicks elsewhere
        int chosen = TrackPopupMenu(menu, TpmReturnCmd | TpmRightButton, p.X, p.Y, 0, owner, 0);
        DestroyMenu(menu);
        if (chosen > 0) CommandChosen?.Invoke(chosen);
    }

    public void Dispose() { if (threadId != 0) Native.PostThreadMessage(threadId, Native.WmQuit, 0, 0); }
}
