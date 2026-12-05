using HighTemplar.Engine;

namespace HighTemplar.Application;

/// <summary>What shutdown needs to know about a running dictation session.</summary>
public interface IShutdownSession
{
    bool IsActive { get; }
    /// <summary>Finish the take in flight (transcribe, rewrite, save, insert) and end the session.</summary>
    Task StopAsync();
    /// <summary>Abandon the session: stop recording and cancel in-flight provider calls. Transcripts already saved are kept.</summary>
    Task CancelAsync();
}

/// <summary><see cref="IShutdownSession"/> over the real <see cref="DictationService"/>.</summary>
public sealed class DictationShutdownSession(DictationService dictation) : IShutdownSession
{
    public bool IsActive => dictation.State is not (DictationState.Idle or DictationState.Completed or DictationState.Failed);
    public Task StopAsync() => dictation.StopAsync();
    public Task CancelAsync() => dictation.CancelAsync();
}

/// <summary>How long each shutdown step may take before the next one runs regardless.</summary>
public sealed record ShutdownBudget(TimeSpan Stop, TimeSpan Cancel, TimeSpan Dispose)
{
    public static ShutdownBudget Default { get; } = new(TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
}

/// <summary>
/// Ordered, bounded application shutdown. An active session is stopped first (so the take being transcribed is saved, not abandoned),
/// and cancelled if that overruns its budget; only then are the owned objects disposed, in the order given, each in its own guard so one
/// failure or hang cannot stop the rest. It never throws, so the host can always exit afterwards.
/// </summary>
public static class AppShutdown
{
    /// <param name="owned">Disposed in this order. Each may be <see cref="IAsyncDisposable"/>, <see cref="IDisposable"/> or null.</param>
    /// <param name="onProblem">Receives a short description (never text from a transcript) of a step that failed or timed out.</param>
    public static async Task RunAsync(IShutdownSession? session, ShutdownBudget budget, IEnumerable<object?> owned, Action<string>? onProblem = null)
    {
        void Problem(string text) { try { onProblem?.Invoke(text); } catch (Exception) { } }

        try
        {
            if (session is { IsActive: true })
            {
                if (!await Bounded(session.StopAsync, budget.Stop, Problem, "stop"))
                    await Bounded(session.CancelAsync, budget.Cancel, Problem, "cancel");
            }
        }
        catch (Exception e) { Problem($"session: {e.GetType().Name}"); }

        foreach (var item in owned)
        {
            if (item is null) continue;
            try
            {
                if (item is IAsyncDisposable asyncDisposable) await Bounded(() => asyncDisposable.DisposeAsync().AsTask(), budget.Dispose, Problem, item.GetType().Name);
                else if (item is IDisposable disposable) disposable.Dispose();
            }
            catch (Exception e) { Problem($"{item.GetType().Name}: {e.GetType().Name}"); }
        }
    }

    /// <summary>True when the step finished within the budget without failing. A step that overruns keeps running unobserved.</summary>
    static async Task<bool> Bounded(Func<Task> step, TimeSpan budget, Action<string> problem, string name)
    {
        Task task;
        try { task = step(); }
        catch (Exception e) { problem($"{name}: {e.GetType().Name}"); return false; }
        using var timer = new CancellationTokenSource();
        var winner = await Task.WhenAny(task, Task.Delay(budget, timer.Token));
        if (winner != task) { problem($"{name}: timed out"); _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); return false; }
        timer.Cancel();
        if (task.IsFaulted) { problem($"{name}: {task.Exception!.GetBaseException().GetType().Name}"); return false; }
        return !task.IsCanceled;
    }
}
