using System.Diagnostics;
using System.Text;
using HighTemplar.Engine;

namespace HighTemplar.Windows;

/// <summary>Captures and observes the foreground window as <see cref="TargetInfo"/> evidence. Control-level evidence (UIA) is a later refinement.</summary>
public sealed class WinTargetService(int ownProcessId, Func<bool>? selfElevated = null, IEnumerable<AppProfile>? profiles = null, IUiaProbe? uia = null) : ITargetService
{
    public Task<TargetInfo> CaptureAsync(CancellationToken ct) => Task.FromResult(Read(Native.GetForegroundWindow()));

    public Task<TargetInfo> ObserveAsync(TargetInfo captured, CancellationToken ct)
    {
        bool exists = captured.WindowHandle != 0 && Native.IsWindow((nint)captured.WindowHandle);
        var now = Read(Native.GetForegroundWindow());
        return Task.FromResult(exists ? now : now with { WindowExists = false });
    }

    TargetInfo Read(nint hwnd)
    {
        if (hwnd == 0) return new() { WindowExists = false, Supported = false };
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        string name = "";
        try { name = Process.GetProcessById((int)pid).ProcessName.ToLowerInvariant(); } catch { }
        var profile = AppProfiles.Find(name, profiles);
        var (control, isPassword) = FocusedControl(hwnd);
        var ev = pid == ownProcessId ? null : uia?.ReadFocused();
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
