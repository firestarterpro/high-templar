using System.Diagnostics;
using System.Text;
using HighTemplar.Engine;

namespace HighTemplar.Windows;

/// <summary>Captures and observes the foreground window as <see cref="TargetInfo"/> evidence. Control-level evidence (UIA) is a later refinement.</summary>
public sealed class WinTargetService(int ownProcessId, Func<bool>? selfElevated = null, IEnumerable<AppProfile>? profiles = null, IUiaProbe? uia = null) : ITargetService
{
    /// <summary>
    /// The destination is the foreground window, except when that is High Templar itself (the Start button, the palette, or the hotkey
    /// pressed with the Command Center in front). Then it is the app the user was in just before: the first real window behind ours.
    /// </summary>
    public Task<TargetInfo> CaptureAsync(CancellationToken ct)
    {
        nint front = Native.GetForegroundWindow();
        if (front != 0 && OwnerPid(front) == ownProcessId && PreviousApp(front) is { } before) return Task.FromResult(Read(before));
        return Task.FromResult(Read(front));
    }

    /// <summary>
    /// Observes the current foreground. If High Templar has focus (for example the user pressed Stop on its button) and the captured
    /// destination still exists, focus is handed back to it first, so the paste goes where the user was working.
    /// </summary>
    public async Task<TargetInfo> ObserveAsync(TargetInfo captured, CancellationToken ct)
    {
        bool exists = captured.WindowHandle != 0 && Native.IsWindow((nint)captured.WindowHandle);
        nint front = Native.GetForegroundWindow();
        if (exists && !captured.IsHighTemplar && front != (nint)captured.WindowHandle && OwnerPid(front) == ownProcessId)
        {
            Native.SetForegroundWindow((nint)captured.WindowHandle);
            for (int i = 0; i < 20 && Native.GetForegroundWindow() != (nint)captured.WindowHandle; i++) await Task.Delay(25, ct);
            await Task.Delay(60, ct); // let the target restore its focused control before keys are sent
        }
        var now = Read(Native.GetForegroundWindow());
        return exists ? now : now with { WindowExists = false };
    }

    static uint OwnerPid(nint hwnd) { Native.GetWindowThreadProcessId(hwnd, out uint pid); return pid; }

    nint? PreviousApp(nint front)
    {
        var all = new List<WindowCandidate>();
        for (nint w = front, n = 0; w != 0 && n < 200; w = Native.GetWindow(w, Native.GwHwndNext), n++)
        {
            Native.GetWindowThreadProcessId(w, out uint pid);
            long ex = (long)Native.GetWindowLongPtr(w, Native.GwlExStyle);
            Native.DwmGetWindowAttribute(w, Native.DwmaCloaked, out int cloaked, 4);
            all.Add(new(w, (int)pid, TopClass(w), Title(w), Native.IsWindowVisible(w), Native.IsIconic(w), cloaked != 0, (ex & Native.WsExToolWindow) != 0));
        }
        var pick = TargetPicker.PickPrevious(all, ownProcessId);
        return pick is null ? null : pick.Handle;
    }

    TargetInfo Read(nint hwnd)
    {
        if (hwnd == 0) return new() { WindowExists = false, Supported = false };
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        string name = "";
        try { name = Process.GetProcessById((int)pid).ProcessName.ToLowerInvariant(); } catch { }
        var profile = AppProfiles.Find(name, profiles);
        var (control, isPassword) = FocusedControl(hwnd);
        // UIA reads the system-wide focused element, which is only this window's when it is in front.
        var ev = pid == ownProcessId || hwnd != Native.GetForegroundWindow() ? null : uia?.ReadFocused();
        return new()
        {
            WindowHandle = hwnd,
            ProcessId = (int)pid,
            ProcessName = name,
            AppLabel = name,
            WindowTitle = Title(hwnd),
            Class = profile?.Class ?? ControlHeuristics.ClassifyWindow(TopClass(hwnd)),
            IsElevated = IsElevated((int)pid),
            SelfElevated = selfElevated?.Invoke() ?? IsElevated(ownProcessId),
            ControlKey = control,
            IsProtectedField = isPassword || ev is { Known: true, IsPassword: true },
            SupportsUiaValue = ev is { Known: true, SupportsValueWrite: true },
            IsHighTemplar = pid == ownProcessId,
        };
    }

    /// <summary>
    /// Focused control of the foreground thread. Detects classic Win32 password edits (ES_PASSWORD). Browser and UWP password fields
    /// need UI Automation (IsPassword) and are NOT detected yet.
    /// </summary>
    static (string Key, bool Password) FocusedControl(nint top)
    {
        uint tid = Native.GetWindowThreadProcessId(top, out _);
        var gti = new Native.GuiThreadInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<Native.GuiThreadInfo>() };
        if (!Native.GetGUIThreadInfo(tid, ref gti) || gti.Focus == 0) return ("", false);
        var cls = new StringBuilder(64);
        Native.GetClassName(gti.Focus, cls, cls.Capacity);
        long style = (long)Native.GetWindowLongPtr(gti.Focus, Native.GwlStyle);
        return ($"{gti.Focus:x}", ControlHeuristics.IsPasswordEdit(cls.ToString(), style));
    }

    static string TopClass(nint hwnd)
    {
        var sb = new StringBuilder(128);
        return Native.GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }

    static string Title(nint hwnd)
    {
        var sb = new StringBuilder(256);
        return Native.GetWindowText(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }

    static bool IsElevated(int pid)
    {
        nint proc = Native.OpenProcess(0x1000, false, (uint)pid); // QUERY_LIMITED_INFORMATION
        if (proc == 0) return true; // cannot even open it: treat as higher privilege, never as insertable
        try
        {
            if (!Native.OpenProcessToken(proc, 0x0008, out nint tok)) return true;
            try { return Native.GetTokenInformation(tok, 20 /*TokenElevation*/, out int e, 4, out _) && e != 0; }
            finally { Native.CloseHandle(tok); }
        }
        finally { Native.CloseHandle(proc); }
    }
}
