namespace HighTemplar.Windows;

/// <summary>
/// Polls a virtual key to turn press and release into hold-to-talk events (RegisterHotKey only reports the press).
/// The host wires <see cref="Pressed"/> and <see cref="Released"/> to DictationService.HoldStartAsync and HoldStopAsync.
/// The key is not swallowed: the foreground app still receives it. Only a bare press counts. The key pressed together with Ctrl, Alt,
/// Shift or Windows (a shortcut for another app) never starts dictation, a key that is already down when watching starts is ignored
/// until it has been released, and a modifier pressed during a hold ends it.
/// </summary>
public sealed class HoldKeyWatcher(int virtualKey, Func<int, bool>? isDown = null, TimeSpan? interval = null) : IDisposable
{
    const int VkShift = 0x10, VkControl = 0x11, VkMenu = 0x12, VkLWin = 0x5B, VkRWin = 0x5C;

    readonly CancellationTokenSource cts = new();
    readonly Func<int, bool> down = isDown ?? (vk => (Native.GetAsyncKeyState(vk) & 0x8000) != 0);
    int started;
    public event Action? Pressed, Released;

    /// <summary>True for the generic and left/right Shift, Ctrl, Alt and Windows keys.</summary>
    public static bool IsModifierKey(int vk) => vk is VkShift or VkControl or VkMenu or VkLWin or VkRWin or (>= 0xA0 and <= 0xA5);

    bool AnyModifierDown() => down(VkControl) || down(VkMenu) || down(VkShift) || down(VkLWin) || down(VkRWin);

    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) != 0) return;
        // Sampled here, not on the polling thread: a key already held at start must not look like a fresh press.
        bool ignoreUntilReleased = down(virtualKey);
        Task.Run(async () =>
        {
            bool active = false; // Pressed has been raised and Released has not
            var wait = interval ?? TimeSpan.FromMilliseconds(15);
            using var timer = new PeriodicTimer(wait);
            try
            {
                while (await timer.WaitForNextTickAsync(cts.Token))
                {
                    if (!down(virtualKey))
                    {
                        ignoreUntilReleased = false;
                        if (active) { active = false; Raise(Released); }
                        continue;
                    }
                    bool modifier = AnyModifierDown();
                    if (active)
                    {
                        if (modifier) { active = false; ignoreUntilReleased = true; Raise(Released); } // Ctrl+F9 mid-hold: stop, and do not restart until the key is let go
                    }
                    else if (!ignoreUntilReleased)
                    {
                        if (modifier) ignoreUntilReleased = true; // a shortcut for another app
                        else { active = true; Raise(Pressed); }
                    }
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    static void Raise(Action? handler)
    {
        try { handler?.Invoke(); } catch (Exception) { } // a throwing subscriber must not end the watch loop
    }

    public void Dispose() { try { cts.Cancel(); } finally { cts.Dispose(); } }
}
