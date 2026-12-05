using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace HighTemplar.Windows;

/// <summary>
/// One entry of the tray menu. <see cref="Id"/> is what the menu returns; <see cref="Command"/> is an optional stable name the host
/// can switch on, so the command it runs is the one that was shown (not whatever is at that position in a menu rebuilt later).
/// </summary>
public sealed record TrayEntry(int Id, string Title, bool Enabled, string Command = "");

/// <summary>
/// Notification-area icon on its own message-window thread. Left click raises <see cref="Opened"/>, right click shows the menu
/// returned by <c>buildMenu</c> (called on the tray thread) and raises <see cref="EntryChosen"/> with the entry that was displayed and
/// <see cref="CommandChosen"/> with its id. The window is a hidden top-level tool window (a message-only window never receives the
/// TaskbarCreated broadcast), so the icon is added again after Explorer restarts, and added late when the shell was not ready at
/// startup. The window class and window procedure are static, so any number of instances can coexist. The constructor returns once
/// the window exists; Dispose removes the icon on the tray thread and waits (bounded) for it to finish.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    const uint WmUser = 0x0400, CallbackMsg = WmUser + 1, NimAdd = 0, NimDelete = 2, NifMessage = 1, NifIcon = 2, NifTip = 4;
    const uint WmLButtonUp = 0x0202, WmRButtonUp = 0x0205, WmDestroy = 0x0002, WmClose = 0x0010, WmNull = 0, WmTimer = 0x0113;
    const uint MfString = 0, MfGrayed = 1, TpmReturnCmd = 0x100, TpmRightButton = 2, ImageIcon = 1, LrLoadFromFile = 0x10;
    const uint WsPopup = 0x80000000, WsExToolWindow = 0x80;
    const int ErrorClassAlreadyExists = 1410, MaxAddRetries = 10;
    const nuint RetryTimerId = 1;
    const string ClassName = "HighTemplarTray";

    delegate nint WndProc(nint hwnd, uint msg, nuint w, nint l);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WndClass { public uint Size, Style; public nint Proc; public int ClsExtra, WndExtra; public nint Inst, Icon, Cursor, Bg; public string? Menu, Class; public nint IconSm; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct NotifyIconData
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

    /// <summary>Shell_NotifyIcon, replaceable in tests (there is no shell tray in a test run).</summary>
    internal delegate bool NotifyFn(uint message, ref NotifyIconData data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern ushort RegisterClassEx(ref WndClass c);
    [DllImport("user32.dll")] static extern nint DefWindowProc(nint h, uint m, nuint w, nint l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] static extern void PostQuitMessage(int code);
    [DllImport("user32.dll")] static extern nuint SetTimer(nint hwnd, nuint id, uint ms, nint proc);
    [DllImport("user32.dll")] static extern bool KillTimer(nint hwnd, nuint id);
    [DllImport("user32.dll")] static extern bool DestroyIcon(nint icon);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandle(string? name);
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
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")] static extern bool Shell_NotifyIcon(uint msg, ref NotifyIconData data);

    // One window class and one window procedure for the whole process. The procedure finds its instance by window handle, so a
    // second TrayIcon (or one created after another was disposed) never reaches the first instance's handlers.
    static readonly WndProc StaticProc = StaticHandle;
    static readonly ConcurrentDictionary<nint, TrayIcon> Instances = new();
    static readonly object ClassLock = new();
    static bool classRegistered;
    internal static readonly uint TaskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

    readonly string tip, iconPath;
    readonly Func<IReadOnlyList<TrayEntry>> buildMenu;
    readonly NotifyFn notify;
    readonly TimeSpan retryInterval;
    readonly Thread thread;
    readonly ManualResetEventSlim ready = new(false);
    nint hwnd, icon;
    bool iconOwned;
    int retries, stopRequested, disposed;

    public event Action? Opened;
    /// <summary>The id of the entry the user picked.</summary>
    public event Action<int>? CommandChosen;
    /// <summary>The entry the user picked, exactly as it was displayed (not re-resolved against a menu rebuilt later).</summary>
    public event Action<TrayEntry>? EntryChosen;

    public TrayIcon(string tip, string iconPath, Func<IReadOnlyList<TrayEntry>> buildMenu) : this(tip, iconPath, buildMenu, null, null) { }

    internal TrayIcon(string tip, string iconPath, Func<IReadOnlyList<TrayEntry>> buildMenu, NotifyFn? notify, TimeSpan? retryInterval)
    {
        this.tip = tip; this.iconPath = iconPath; this.buildMenu = buildMenu;
        this.notify = notify ?? Shell_NotifyIcon;
        this.retryInterval = retryInterval ?? TimeSpan.FromSeconds(2);
        thread = new(Run) { IsBackground = true, Name = "HighTemplar.Tray" };
        thread.Start();
        ready.Wait(TimeSpan.FromSeconds(2)); // the window exists when this returns (or creation failed and hwnd is 0)
    }

    /// <summary>Window handle of the tray window; 0 when it could not be created. For tests.</summary>
    internal nint Hwnd => Volatile.Read(ref hwnd);

    internal bool ThreadAlive => thread.IsAlive;

    /// <summary>True while the window procedure still routes messages of this window handle to an instance. For tests.</summary>
    internal static bool IsRegistered(nint hwnd) => Instances.ContainsKey(hwnd);

    /// <summary>RegisterClassEx failing because our own earlier registration exists is not a failure.</summary>
    internal static bool RegistrationSucceeded(ushort atom, int lastError) => atom != 0 || lastError == ErrorClassAlreadyExists;

    static bool EnsureClass()
    {
        lock (ClassLock)
        {
            if (classRegistered) return true;
            var cls = new WndClass
            {
                Size = (uint)Marshal.SizeOf<WndClass>(), Proc = Marshal.GetFunctionPointerForDelegate(StaticProc),
                Inst = GetModuleHandle(null), Class = ClassName
            };
            ushort atom = RegisterClassEx(ref cls);
            if (!RegistrationSucceeded(atom, Marshal.GetLastWin32Error())) return false;
            classRegistered = true;
            return true;
        }
    }

    void Run()
    {
        try
        {
            if (!EnsureClass()) return;
            nint h = Native.CreateWindowEx(WsExToolWindow, ClassName, ClassName, WsPopup, 0, 0, 0, 0, 0, 0, GetModuleHandle(null), 0);
            if (h == 0) return;
            Instances[h] = this;
            Interlocked.Exchange(ref hwnd, h);
            icon = File.Exists(iconPath) ? LoadImage(0, iconPath, ImageIcon, 16, 16, LrLoadFromFile) : 0;
            iconOwned = icon != 0;
            if (icon == 0) icon = LoadIcon(0, 32512); // IDI_APPLICATION (shared, never destroyed)
            TryAdd();
            ready.Set();
            if (Volatile.Read(ref stopRequested) != 0) Native.DestroyWindow(h); // Dispose ran before the window existed
            while (Native.GetMessage(out var msg, 0, 0, 0) > 0) { TranslateMessage(ref msg); DispatchMessage(ref msg); }
            if (Native.IsWindow(h)) Native.DestroyWindow(h); // a stray WM_QUIT: still goes through WM_DESTROY and removes the icon
        }
        finally
        {
            if (iconOwned && icon != 0) DestroyIcon(icon);
            ready.Set();
        }
    }

    NotifyIconData Data(nint ico) => new()
    {
        Size = (uint)Marshal.SizeOf<NotifyIconData>(), Hwnd = Hwnd, Id = 1, Flags = NifMessage | NifIcon | NifTip,
        CallbackMessage = CallbackMsg, Icon = ico, Tip = tip.Length > 127 ? tip[..127] : tip, Info = "", InfoTitle = ""
    };

    /// <summary>NIM_ADD, retried on a short timer when it fails (the shell tray may not exist yet when the app autostarts).</summary>
    void TryAdd()
    {
        var data = Data(icon);
        if (notify(NimAdd, ref data)) { retries = 0; KillTimer(Hwnd, RetryTimerId); return; }
        if (retries < MaxAddRetries) { retries++; SetTimer(Hwnd, RetryTimerId, (uint)Math.Max(1, retryInterval.TotalMilliseconds), 0); }
        else KillTimer(Hwnd, RetryTimerId);
    }

    static nint StaticHandle(nint h, uint msg, nuint w, nint l) =>
        Instances.TryGetValue(h, out var t) ? t.Handle(h, msg, w, l) : DefWindowProc(h, msg, w, l);

    nint Handle(nint h, uint msg, nuint w, nint l)
    {
        try
        {
            if (msg == CallbackMsg)
            {
                uint ev = (uint)(l & 0xFFFF);
                if (ev == WmLButtonUp) Opened?.Invoke();
                else if (ev == WmRButtonUp) ShowMenu(h);
                return 0;
            }
            if (TaskbarCreatedMessage != 0 && msg == TaskbarCreatedMessage) { retries = 0; TryAdd(); return 0; } // Explorer restarted: its tray is empty again
            if (msg == WmTimer && w == RetryTimerId) { TryAdd(); return 0; }
            if (msg == WmDestroy)
            {
                // Removing the icon can throw (a faulting shell call or injected NotifyFn); the registry entry and the message loop must
                // still be released, or the thread never ends and Dispose waits its full bound on every call.
                try
                {
                    KillTimer(h, RetryTimerId);
                    var del = Data(0);
                    notify(NimDelete, ref del);
                }
                finally
                {
                    Instances.TryRemove(h, out _);
                    PostQuitMessage(0);
                }
                return 0;
            }
        }
        catch (Exception) { return 0; } // an exception must never unwind through the native window procedure
        return DefWindowProc(h, msg, w, l);
    }

    void ShowMenu(nint owner)
    {
        IReadOnlyList<TrayEntry> entries;
        try { entries = buildMenu(); } catch (Exception) { return; }
        nint menu = CreatePopupMenu();
        foreach (var e in entries) AppendMenu(menu, MfString | (e.Enabled ? 0u : MfGrayed), (nuint)e.Id, e.Title);
        GetCursorPos(out var p);
        SetForegroundWindow(owner); // required so the menu closes when the user clicks elsewhere
        int chosen = TrackAndPostNull(owner, () => TrackPopupMenu(menu, TpmReturnCmd | TpmRightButton, p.X, p.Y, 0, owner, 0), Native.PostMessage);
        DestroyMenu(menu);
        if (ResolveChosen(entries, chosen) is not { } entry) return;
        CommandChosen?.Invoke(entry.Id);
        EntryChosen?.Invoke(entry);
    }

    /// <summary>The second half of the documented popup-menu recipe: after TrackPopupMenu returns (chosen or dismissed) post WM_NULL to the owner so the menu can be reopened.</summary>
    internal static int TrackAndPostNull(nint owner, Func<int> track, Func<nint, uint, nuint, nint, bool> post)
    {
        try { return track(); }
        finally { post(owner, WmNull, 0, 0); }
    }

    /// <summary>The displayed entry for the id the menu returned. Nothing for a dismissed menu (0) or a disabled entry.</summary>
    internal static TrayEntry? ResolveChosen(IReadOnlyList<TrayEntry> shown, int id) =>
        id > 0 ? shown.FirstOrDefault(e => e.Id == id && e.Enabled) : null;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        Interlocked.Exchange(ref stopRequested, 1);
        nint h = Hwnd;
        if (h != 0) Native.PostMessage(h, WmClose, 0, 0); // DefWindowProc -> DestroyWindow -> WM_DESTROY removes the icon on the tray thread
        if (thread.ManagedThreadId != Environment.CurrentManagedThreadId) thread.Join(TimeSpan.FromSeconds(2));
    }
}
