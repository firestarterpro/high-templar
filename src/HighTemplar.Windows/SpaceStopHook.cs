using System.Runtime.InteropServices;

namespace HighTemplar.Windows;

/// <summary>
/// Spacebar stops the current take. A low-level keyboard hook is installed only while <see cref="Arm"/> is in effect (a take is
/// recording) and removed by <see cref="Disarm"/>, so Space is never touched at any other time. While armed, an un-modified Space press
/// is swallowed (the key-down and its key-up never reach the focused app, so no space is typed) and <see cref="StopRequested"/> fires
/// once. Keys sent by other programs (injected input) and presses with Ctrl, Alt or Win held pass through untouched. The hook callback
/// does nothing but a few flag checks: the event is raised on a pool thread, because a slow low-level hook stalls all keyboard input.
/// </summary>
public sealed class SpaceStopHook : IDisposable
{
    const int WhKeyboardLl = 13, WmKeyDown = 0x0100, WmKeyUp = 0x0101, WmSysKeyDown = 0x0104, WmSysKeyUp = 0x0105;
    const uint VkSpace = 0x20, LlkhfInjected = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    struct KbdLlHookStruct { public uint VkCode, ScanCode, Flags, Time; public nuint Extra; }

    delegate nint HookProc(int code, nuint wParam, nint lParam);
    [DllImport("user32.dll", SetLastError = true)] static extern nint SetWindowsHookEx(int id, HookProc proc, nint module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint hook, int code, nuint wParam, nint lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandle(string? name);

    readonly object gate = new();
    readonly HookProc proc;
    Thread? thread;
    uint threadId;
    volatile bool swallowedDown;

    public event Action? StopRequested;

    public SpaceStopHook() { proc = Callback; }

    public bool Armed { get { lock (gate) return thread is not null; } }

    public void Arm()
    {
        lock (gate)
        {
            if (thread is not null) return;
            swallowedDown = false;
            var ready = new ManualResetEventSlim();
            thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "HighTemplar.SpaceStop" };
            thread.Start();
            ready.Wait(TimeSpan.FromSeconds(2));
        }
    }

    public void Disarm()
    {
        Thread? t; uint id;
        lock (gate) { t = thread; id = threadId; thread = null; threadId = 0; }
        if (t is null) return;
        if (id != 0) Native.PostThreadMessage(id, Native.WmQuit, 0, 0);
    }

    void Run(ManualResetEventSlim ready)
    {
        threadId = Native.GetCurrentThreadId();
        nint hook = SetWindowsHookEx(WhKeyboardLl, proc, GetModuleHandle(null), 0);
        ready.Set();
        if (hook == 0) { lock (gate) { if (threadId == Native.GetCurrentThreadId()) { thread = null; threadId = 0; } } return; }
        while (Native.GetMessage(out _, 0, 0, 0) > 0) { }
        UnhookWindowsHookEx(hook);
    }

    nint Callback(int code, nuint wParam, nint lParam)
    {
        if (code >= 0)
        {
            var kb = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
            if (kb.VkCode == VkSpace && (kb.Flags & LlkhfInjected) == 0)
            {
                int msg = (int)wParam;
                if (msg is WmKeyDown or WmSysKeyDown)
                {
                    if (swallowedDown) return 1; // auto-repeat of a press already taken
                    if (!ModifierHeld())
                    {
                        swallowedDown = true;
                        ThreadPool.QueueUserWorkItem(_ => { try { StopRequested?.Invoke(); } catch (Exception) { } });
                        return 1;
                    }
                }
                else if (msg is WmKeyUp or WmSysKeyUp && swallowedDown)
                {
                    swallowedDown = false;
                    return 1;
                }
            }
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    static bool ModifierHeld() =>
        (Native.GetAsyncKeyState(Native.VkControl) & 0x8000) != 0 || (Native.GetAsyncKeyState(Native.VkMenu) & 0x8000) != 0 ||
        (Native.GetAsyncKeyState(Native.VkLWin) & 0x8000) != 0 || (Native.GetAsyncKeyState(Native.VkRWin) & 0x8000) != 0;

    public void Dispose() => Disarm();
}
