using System.Diagnostics;
using System.Text;
using HighTemplar.Engine;

namespace HighTemplar.Windows;

/// <summary>Captures and observes the foreground window as <see cref="TargetInfo"/> evidence. Control-level evidence (UIA) is a later refinement.</summary>
public sealed class WinTargetService(int ownProcessId, Func<bool>? selfElevated = null, IEnumerable<AppProfile>? profiles = null, IUiaProbe? uia = null, TimeSpan? uiaTimeout = null) : ITargetService
{
    readonly TimeSpan readTimeout = uiaTimeout ?? TimeSpan.FromMilliseconds(1500);
    // A synchronous probe that did not answer is still running on a pool thread; do not start another until it returns.
    Task<UiaEvidence>? stuckSyncRead;

    /// <summary>
    /// The destination is the foreground window, except when that is High Templar itself (the Start button, the palette, or the hotkey
    /// pressed with the Command Center in front). Then it is the app the user was in just before: the first real window behind ours.
    /// </summary>
    public Task<TargetInfo> CaptureAsync(CancellationToken ct)
    {
        nint front = Native.GetForegroundWindow();
        if (front != 0 && OwnerPid(front) == ownProcessId && PreviousApp(front) is { } before) return ReadAsync(before, ct);
        return ReadAsync(front, ct);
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
        var now = await ReadAsync(Native.GetForegroundWindow(), ct);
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

    async Task<TargetInfo> ReadAsync(nint hwnd, CancellationToken ct)
    {
        if (hwnd == 0) return new() { WindowExists = false, Supported = false };
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        string name = "";
        try { using var proc = Process.GetProcessById((int)pid); name = proc.ProcessName.ToLowerInvariant(); } catch { }
        var profile = AppProfiles.Find(name, profiles);
        var (control, isPassword) = FocusedControl(hwnd);
        // UIA reads the system-wide focused element, which is only this window's when it is in front (and never our own).
        bool uiaApplicable = pid != ownProcessId && hwnd == Native.GetForegroundWindow();
        var ev = uiaApplicable ? await ReadUiaBoundedAsync(ct) : null;
        var cls = profile?.Class ?? ControlHeuristics.ClassifyWindow(TopClass(hwnd));
        var (isProtected, unverified) = ControlHeuristics.ResolveProtection(cls, isPassword, control.Length > 0, ev, uiaApplicable);
        return new()
        {
            WindowHandle = hwnd,
            ProcessId = (int)pid,
            ProcessName = name,
            AppLabel = name,
            WindowTitle = Title(hwnd),
            Class = cls,
            IsElevated = IsElevated((int)pid),
            SelfElevated = selfElevated?.Invoke() ?? IsElevated(ownProcessId),
            ControlKey = control,
            IsProtectedField = isProtected,
            ProtectionUnverified = unverified,
            SupportsUiaValue = ev is { Known: true, SupportsValueWrite: true },
            IsHighTemplar = pid == ownProcessId,
        };
    }

    /// <summary>
    /// A hung UI Automation provider (a busy browser) must not hang the coordinator in the Inserting state: no answer within the bound
    /// is "unknown". Never blocks the calling thread (the hotkey path runs on the UI thread) and honours cancellation.
    /// </summary>
    internal async Task<UiaEvidence> ReadUiaBoundedAsync(CancellationToken ct)
    {
        var unknown = new UiaEvidence(false, false, false, "");
        if (uia is null) return unknown;
        try
        {
            Task<UiaEvidence> read;
            if (uia is IUiaProbeAsync probe) read = probe.ReadFocusedAsync(ct);
            else
            {
                var stuck = Volatile.Read(ref stuckSyncRead);
                if (stuck is { IsCompleted: false }) return unknown; // fail closed without adding another blocked worker
                read = Task.Run(uia.ReadFocused);
                Volatile.Write(ref stuckSyncRead, read);
            }
            var finished = await Task.WhenAny(read, Task.Delay(readTimeout, ct));
            if (finished != read) { ct.ThrowIfCancellationRequested(); _ = read.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); return unknown; }
            return await read;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return unknown; }
    }

    /// <summary>
    /// Focused control of the foreground thread. Detects classic Win32 password edits (ES_PASSWORD). Browser and UWP password fields
    /// need UI Automation (IsPassword) and are NOT detected yet.
    /// </summary>
    internal static (string Key, bool Password) FocusedControl(nint top)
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
