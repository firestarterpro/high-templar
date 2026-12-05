namespace HighTemplar.Windows;

/// <summary>
/// Polls a virtual key to turn press and release into hold-to-talk events (RegisterHotKey only reports the press).
/// The host wires <see cref="Pressed"/> and <see cref="Released"/> to DictationService.HoldStartAsync and HoldStopAsync.
/// </summary>
public sealed class HoldKeyWatcher(int virtualKey, Func<int, bool>? isDown = null, TimeSpan? interval = null) : IDisposable
{
    readonly CancellationTokenSource cts = new();
    readonly Func<int, bool> down = isDown ?? (vk => (Native.GetAsyncKeyState(vk) & 0x8000) != 0);
    public event Action? Pressed, Released;

    public void Start() => Task.Run(async () =>
    {
        bool was = false;
        var wait = interval ?? TimeSpan.FromMilliseconds(15);
        using var timer = new PeriodicTimer(wait);
        try
        {
            while (await timer.WaitForNextTickAsync(cts.Token))
            {
                bool now = down(virtualKey);
                if (now && !was) Pressed?.Invoke();
                else if (!now && was) Released?.Invoke();
                was = now;
            }
        }
        catch (OperationCanceledException) { }
    });

    public void Dispose() => cts.Cancel();
}
