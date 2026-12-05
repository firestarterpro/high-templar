using System.Runtime.InteropServices;
using HighTemplar.Windows.Native;
using HighTemplar.Windows.Shell;

namespace HighTemplar.Windows.Hotkeys;

public enum HotkeyAction { Toggle, HoldToTalk }

/// <summary>Chord strings as stored in settings, e.g. "Ctrl+Alt+Space". Null or empty disables that action.</summary>
public sealed record HotkeyBindings(string? Toggle, string? HoldToTalk);

public sealed record HotkeyFailure(HotkeyAction Action, string Chord, string Message);

public sealed record HotkeyApplyResult(IReadOnlyList<HotkeyFailure> Failures)
{
    public bool Ok => Failures.Count == 0;
}

public interface IHotkeyService : IDisposable
{
    /// <summary>The host wires these to DictationService.ToggleAsync, HoldStartAsync and HoldStopAsync.</summary>
    event EventHandler? ToggleRequested;
    event EventHandler? HoldStartRequested;
    event EventHandler? HoldStopRequested;
    /// <summary>(Re)register bindings. Unregisters the previous set first; failures (bad chord, conflict with another app) are returned, not thrown.</summary>
    Task<HotkeyApplyResult> ApplyAsync(HotkeyBindings bindings);
}

/// <summary>
/// RegisterHotKey on the message-only window. Hold-to-talk additionally installs a low-level keyboard hook only while the chord is held,
/// to catch the key-up (RegisterHotKey reports presses only). A polling fallback ends a hold if Windows drops the hook.
/// </summary>
public sealed class HotkeyService : IHotkeyService
{
    const int ToggleId = 0x4854, HoldId = 0x4855;
    readonly MessageWindowHost host;
    readonly Win32.HookProc hookProc;
    HotkeyChord? hold;
    nint hook;
    Timer? poll;
    bool holding;
    bool registeredToggle, registeredHold;

    public HotkeyService(MessageWindowHost host)
    {
        this.host = host;
        hookProc = OnKey;
        host.HotKey += OnHotKey;
    }

    public event EventHandler? ToggleRequested;
    public event EventHandler? HoldStartRequested;
    public event EventHandler? HoldStopRequested;

    public Task<HotkeyApplyResult> ApplyAsync(HotkeyBindings bindings) => host.InvokeAsync(() => Apply(bindings));

    HotkeyApplyResult Apply(HotkeyBindings b)
    {
        EndHold(raise: holding);
        if (registeredToggle) Win32.UnregisterHotKey(host.Handle, ToggleId);
        if (registeredHold) Win32.UnregisterHotKey(host.Handle, HoldId);
        registeredToggle = registeredHold = false;
        hold = null;

        var failures = new List<HotkeyFailure>();
        HotkeyChord? toggle = Parse(HotkeyAction.Toggle, b.Toggle, failures);
        HotkeyChord? holdChord = Parse(HotkeyAction.HoldToTalk, b.HoldToTalk, failures);
        if (toggle is { } t && holdChord is { } h && t == h)
        {
            failures.Add(new(HotkeyAction.HoldToTalk, h.ToString(), "Hold-to-talk uses the same chord as toggle."));
            holdChord = null;
        }
        if (toggle is { } tc) registeredToggle = Register(ToggleId, HotkeyAction.Toggle, tc, failures);
        if (holdChord is { } hc && Register(HoldId, HotkeyAction.HoldToTalk, hc, failures)) { registeredHold = true; hold = hc; }
        return new HotkeyApplyResult(failures);
    }

    static HotkeyChord? Parse(HotkeyAction action, string? text, List<HotkeyFailure> failures)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (HotkeyChord.TryParse(text, out var chord, out var error)) return chord;
        failures.Add(new(action, text, error));
        return null;
    }

    bool Register(int id, HotkeyAction action, HotkeyChord chord, List<HotkeyFailure> failures)
    {
        // MOD_NOREPEAT stops auto-repeat from re-firing while held.
        uint mods = (uint)chord.Modifiers | 0x4000;
        if (Win32.RegisterHotKey(host.Handle, id, mods, (uint)chord.VirtualKey)) return true;
        int err = Marshal.GetLastWin32Error();
        failures.Add(new(action, chord.ToString(),
            err == 1409 ? "Another program already uses this hotkey." : $"Windows could not register this hotkey (error {err})."));
        return false;
    }

    void OnHotKey(int id)
    {
        if (id == ToggleId) Raise(ToggleRequested);
        else if (id == HoldId && hold is { } chord && !holding) BeginHold(chord);
    }

    void BeginHold(HotkeyChord chord)
    {
        holding = true;
        Raise(HoldStartRequested);
        hook = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, hookProc, Win32.GetModuleHandle(null), 0);
        // The key can be released before the hook exists, and the hook can be dropped by Windows; poll as a fallback.
        poll = new Timer(_ =>
        {
            if (!holding) return;
            if (Win32.GetAsyncKeyState(chord.VirtualKey) >= 0) host.InvokeAsync(() => { EndHold(raise: true); return 0; });
        }, null, 150, 100);
    }

    nint OnKey(int code, nint wParam, nint lParam)
    {
        if (code >= 0 && holding && hold is { } chord && ((int)wParam == Win32.WM_KEYUP || (int)wParam == Win32.WM_SYSKEYUP))
        {
            int vk = Marshal.ReadInt32(lParam);
            if (chord.ReleaseKeys().Contains(vk)) EndHold(raise: true);
        }
        return Win32.CallNextHookEx(0, code, wParam, lParam); // never swallow input
    }

    void EndHold(bool raise)
    {
        if (!holding) return;
        holding = false;
        poll?.Dispose();
        poll = null;
        if (hook != 0) { Win32.UnhookWindowsHookEx(hook); hook = 0; }
        if (raise) Raise(HoldStopRequested);
    }

    void Raise(EventHandler? handler)
    {
        if (handler is null) return;
        // Off the hook/loop thread: a slow handler must never stall keyboard input.
        ThreadPool.QueueUserWorkItem(_ => { try { handler(this, EventArgs.Empty); } catch { } });
    }

    public void Dispose()
    {
        host.HotKey -= OnHotKey;
        try { host.InvokeAsync(() => { EndHold(raise: false); Win32.UnregisterHotKey(host.Handle, ToggleId); Win32.UnregisterHotKey(host.Handle, HoldId); return 0; }).Wait(1000); }
        catch { }
    }
}
