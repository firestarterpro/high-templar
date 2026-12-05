namespace HighTemplar.Windows;

/// <summary>
/// System-wide toggle hotkey on its own message-only window thread (no UI framework dependency). RegisterHotKey fails if another app
/// owns the chord, which is reported through <see cref="Registered"/> instead of being swallowed.
/// </summary>
public sealed class GlobalHotkey : IDisposable
{
    public const uint ModAlt = 1, ModControl = 2, ModShift = 4, ModWin = 8, ModNoRepeat = 0x4000;
    readonly Thread thread;
    readonly TaskCompletionSource<bool> ready = new();
    uint threadId;
    public event Action? Pressed;
    public Task<bool> Registered => ready.Task;

    public GlobalHotkey(uint modifiers, uint virtualKey)
    {
        thread = new(() => Run(modifiers | ModNoRepeat, virtualKey)) { IsBackground = true, Name = "HighTemplar.Hotkey" };
        thread.Start();
    }

    void Run(uint mods, uint vk)
    {
        threadId = Native.GetCurrentThreadId();
        nint hwnd = Native.CreateWindowEx(0, "STATIC", "HighTemplarHotkey", 0, 0, 0, 0, 0, Native.HwndMessage, 0, 0, 0);
        bool ok = hwnd != 0 && Native.RegisterHotKey(hwnd, 1, mods, vk);
        ready.TrySetResult(ok);
        if (!ok) { if (hwnd != 0) Native.DestroyWindow(hwnd); return; }
        while (Native.GetMessage(out var msg, 0, 0, 0) > 0)
            if (msg.Message == Native.WmHotkey) Pressed?.Invoke();
        Native.UnregisterHotKey(hwnd, 1);
        Native.DestroyWindow(hwnd);
    }

    public void Dispose() { if (threadId != 0) Native.PostThreadMessage(threadId, Native.WmQuit, 0, 0); }
}
