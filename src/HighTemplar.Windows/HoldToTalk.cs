using HighTemplar.Engine;

namespace HighTemplar.Windows;

/// <summary>What hold-to-talk needs from dictation (an adapter over DictationService.HoldStartAsync and HoldStopAsync).</summary>
public interface IHoldDictation
{
    Task HoldStartAsync();
    Task HoldStopAsync();
    /// <summary>
    /// Starts like <see cref="HoldStartAsync"/> but returns why a start did not happen (no microphone, already running).
    /// Adapters over a result-returning service override this; the default wraps <see cref="HoldStartAsync"/> and reports success.
    /// </summary>
    async Task<Result<Guid>> TryHoldStartAsync() { await HoldStartAsync(); return Result<Guid>.Success(Guid.Empty); }
}

/// <summary>
/// Connects a polled key to hold-to-talk. Start and stop run strictly in order on one chain, so a quick tap can never stop before
/// the start finished or start twice. The key is ignored unless <paramref name="enabled"/> says hold style is selected.
/// </summary>
public sealed class HoldToTalkController : IDisposable
{
    readonly HoldKeyWatcher watcher;
    readonly IHoldDictation dictation;
    readonly Func<bool> enabled;
    readonly object gate = new();
    Task chain = Task.CompletedTask;
    bool started;
    volatile bool disposed;

    /// <summary>
    /// Raised (on a pool thread) when a press could not start dictation, with the reason, so the host can tell the user.
    /// Not raised for an already-running session, which is a normal re-press.
    /// </summary>
    public event Action<ReasonCode>? StartFailed;

    public HoldToTalkController(HoldKeyWatcher watcher, IHoldDictation dictation, Func<bool> enabled)
    {
        this.watcher = watcher; this.dictation = dictation; this.enabled = enabled;
        watcher.Pressed += OnPressed;
        watcher.Released += OnReleased;
    }

    public void Start() => watcher.Start();
    /// <summary>Completes when every queued start and stop has run. For tests and shutdown.</summary>
    public Task Idle() { lock (gate) return chain; }

    void Enqueue(Func<Task> step)
    {
        lock (gate) chain = chain.ContinueWith(_ => step(), TaskScheduler.Default).Unwrap();
    }

    void OnPressed() => Enqueue(async () =>
    {
        if (disposed || !enabled() || started) return;
        started = true;
        try
        {
            var r = await dictation.TryHoldStartAsync();
            if (r.Ok) return;
            started = false; // a refused start leaves nothing to stop, and a later press may start again
            if (r.Reason != ReasonCode.AlreadyRunning) ReportFailure(r.Reason);
        }
        catch (Exception) { started = false; ReportFailure(ReasonCode.InternalError); }
    });

    void ReportFailure(ReasonCode reason)
    {
        try { StartFailed?.Invoke(reason); } catch (Exception) { /* a host handler must not break the chain */ }
    }

    void OnReleased() => Enqueue(async () =>
    {
        if (!started) return;
        started = false;
        try { await dictation.HoldStopAsync(); } catch { }
    });

    /// <summary>
    /// Stops listening to the key. A session still held at this point (the host rebinding the key, or quitting) is stopped, after any
    /// queued start has finished, so no recording is left running with nothing to end it. Does not block: await <see cref="Idle"/> to wait.
    /// </summary>
    public void Dispose()
    {
        lock (gate) { if (disposed) return; disposed = true; }
        watcher.Pressed -= OnPressed; watcher.Released -= OnReleased; watcher.Dispose();
        OnReleased();
    }
}

/// <summary>
/// Turns the stored shortcut text ("F9", "Pause", "A") into a virtual-key code. KNOWN LIMITATION (not changed here): a single letter, a
/// digit or "Space" is accepted, and the watcher does not swallow the key, so with such a key every ordinary keystroke of it in any app
/// (a password field included) starts a recording. Restricting hold keys to non-typing keys is a product decision for Settings.
/// </summary>
public static class KeyNames
{
    public static bool TryParse(string? text, out int vk)
    {
        vk = 0;
        var t = (text ?? "").Trim();
        if (t.Length == 0) return false;
        if (t.Length == 1 && char.IsAsciiLetterOrDigit(t[0])) { vk = char.ToUpperInvariant(t[0]); return true; }
        if ((t[0] is 'F' or 'f') && int.TryParse(t.AsSpan(1), out int n) && n is >= 1 and <= 24) { vk = 0x70 + n - 1; return true; }
        vk = t.ToLowerInvariant() switch
        {
            "pause" => 0x13, "scrolllock" => 0x91, "insert" => 0x2D, "home" => 0x24, "end" => 0x23, "pageup" => 0x21, "pagedown" => 0x22,
            "space" => 0x20, "capslock" => 0x14, _ => 0
        };
        // Modifier names ("Ctrl", "Win", ...) are not in the table above, so they parse to 0 and are rejected here: no key in the table is a modifier.
        return vk != 0;
    }
}
