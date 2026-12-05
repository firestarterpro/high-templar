using System.Diagnostics;

namespace HighTemplar.Windows;

public enum UiaCallStatus
{
    /// <summary>The work ran to completion; <see cref="UiaCallResult{T}.Value"/> is its result.</summary>
    Completed,
    /// <summary>The work threw (including the session failing to be created).</summary>
    Faulted,
    /// <summary>The work did not finish in time. It is still running and the worker is now wedged.</summary>
    TimedOut,
    /// <summary>An earlier call is still stuck; this one was refused immediately without queuing.</summary>
    Wedged,
    Disposed
}

public readonly record struct UiaCallResult<T>(UiaCallStatus Status, T? Value, Exception? Error = null);

/// <summary>
/// Runs UI Automation calls on one dedicated, long-lived, background MTA thread. UI Automation clients belong in the multi-threaded
/// apartment; creating the automation object on the WinUI STA thread and then calling it from pool threads gave it no defined
/// apartment. The session is created lazily on the worker thread itself and disposed there.
/// One request at a time (single slot). When a call does not come back in time the worker is flagged wedged and later calls fail
/// immediately instead of queuing or adding blocked pool threads; the flag clears when the stuck call finally returns.
/// </summary>
public sealed class UiaThreadWorker<TSession> : IDisposable where TSession : class
{
    readonly Func<TSession> factory;
    readonly string name;
    readonly Func<TimeSpan> elapsedSince0;
    readonly object sync = new();
    readonly SemaphoreSlim slot = new(1, 1);
    Action<Func<TSession>>? job;
    Thread? thread;
    bool disposed;
    bool wedged;
    long inFlightId, nextId;

    public UiaThreadWorker(Func<TSession> factory, string name = "HighTemplar.Uia") : this(factory, name, null) { }

    /// <param name="clock">Monotonic time source, replaceable in tests so the shared deadline can be driven without waiting.</param>
    internal UiaThreadWorker(Func<TSession> factory, string name, Func<TimeSpan>? clock)
    {
        this.factory = factory;
        this.name = name;
        elapsedSince0 = clock ?? (() => TimeSpan.FromTicks(Stopwatch.GetTimestamp() * TimeSpan.TicksPerSecond / Stopwatch.Frequency));
    }

    /// <summary>True while a call that timed out has not yet returned.</summary>
    public bool Wedged { get { lock (sync) return wedged; } }

    /// <summary>Id of the managed worker thread once started (tests use it to assert the work did not run on the caller).</summary>
    public int? WorkerThreadId { get { lock (sync) return thread?.ManagedThreadId; } }

    /// <summary>
    /// <paramref name="timeout"/> is ONE deadline for the whole request: waiting for the slot and running the work share it, so a call
    /// never takes about twice the bound. A request that got the slot with no time left is not started at all.
    /// </summary>
    public async Task<UiaCallResult<T>> RunAsync<T>(Func<TSession, T> work, TimeSpan timeout, CancellationToken ct = default)
    {
        var started = elapsedSince0();
        lock (sync)
        {
            if (disposed) return new(UiaCallStatus.Disposed, default);
            if (wedged) return new(UiaCallStatus.Wedged, default);
        }
        // The slot is held until the worker has finished the work, not until the caller gives up, so a hung call keeps it.
        if (!await slot.WaitAsync(timeout, ct).ConfigureAwait(false)) return new(UiaCallStatus.TimedOut, default);
        var remaining = timeout - (elapsedSince0() - started);
        if (remaining <= TimeSpan.Zero) { slot.Release(); return new(UiaCallStatus.TimedOut, default); } // the wait used the whole bound: never start late work

        var done = new TaskCompletionSource<UiaCallResult<T>>(TaskCreationOptions.RunContinuationsAsynchronously);
        long id;
        lock (sync)
        {
            if (disposed) { slot.Release(); return new(UiaCallStatus.Disposed, default); }
            id = ++nextId;
            inFlightId = id;
            job = getSession =>
            {
                try { done.TrySetResult(new(UiaCallStatus.Completed, work(getSession()))); } // a failed session creation faults the call and is retried next time
                catch (Exception e) { done.TrySetResult(new(UiaCallStatus.Faulted, default, e)); }
                finally
                {
                    lock (sync) { if (inFlightId == id) { inFlightId = 0; wedged = false; } }
                    slot.Release();
                }
            };
            EnsureThread();
            Monitor.PulseAll(sync);
        }

        try
        {
            var finished = await Task.WhenAny(done.Task, Task.Delay(remaining, ct)).ConfigureAwait(false);
            if (finished == done.Task) return await done.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        // Timed out. Only flag the worker when this very request is still running (it may have finished a moment ago).
        lock (sync) { if (inFlightId == id) wedged = true; }
        if (ct.IsCancellationRequested) ct.ThrowIfCancellationRequested();
        return new(UiaCallStatus.TimedOut, default);
    }

    void EnsureThread() // called under sync
    {
        if (thread is not null) return;
        thread = new Thread(Loop) { IsBackground = true, Name = name };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    void Loop()
    {
        TSession? session = null;
        TSession GetSession() => session ??= factory();
        try
        {
            while (true)
            {
                Action<Func<TSession>> next;
                lock (sync)
                {
                    while (job is null && !disposed) Monitor.Wait(sync);
                    if (job is null) break;
                    next = job; job = null;
                }
                next(GetSession);
            }
        }
        finally { try { (session as IDisposable)?.Dispose(); } catch (Exception) { } }
    }

    public void Dispose()
    {
        Thread? t;
        lock (sync) { if (disposed) return; disposed = true; t = thread; Monitor.PulseAll(sync); }
        if (t is not null && t.ManagedThreadId != Environment.CurrentManagedThreadId) t.Join(1000); // a wedged worker is left to die with the process
    }
}
