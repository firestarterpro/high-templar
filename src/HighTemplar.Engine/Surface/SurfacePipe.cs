using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace HighTemplar.Engine;

/// <summary>
/// Named-pipe transport spike (contract section 2): current-user-only pipe, one JSON message per line, 64 KB cap. High Templar
/// listens; one surface connects at a time (a new connection replaces the old one). Message bodies are never logged: only kind, name,
/// size and elapsed time reach the optional trace callback.
/// </summary>
public sealed class SurfacePipeServer(string pipeName, Func<SurfaceEndpoint> createEndpoint, Action<string>? trace = null) : IAsyncDisposable
{
    readonly CancellationTokenSource stop = new();
    Task? loop;
    readonly object sessionGate = new();
    Connection? current;

    /// <summary>One connected surface. A newer connection replaces an older one, so a stale or stuck client can never lock the pipe.</summary>
    sealed class Connection(NamedPipeServerStream pipe, CancellationTokenSource cts) : IDisposable
    {
        public NamedPipeServerStream Pipe { get; } = pipe;
        public CancellationTokenSource Cts { get; } = cts;
        public SurfaceEndpoint? Endpoint;
        public StreamWriter? Writer;
        public readonly SemaphoreSlim WriteGate = new(1, 1);
        /// <summary>Keeps a response and the events it caused together and in order, and stops two drains from reordering the queue.</summary>
        public readonly SemaphoreSlim Order = new(1, 1);
        public Task? Task;
        public void Cancel() { try { Cts.Cancel(); } catch (ObjectDisposedException) { } try { Pipe.Dispose(); } catch (Exception) { } }
        public void Dispose() { try { Pipe.Dispose(); } catch (Exception) { } Cts.Dispose(); }
    }

    public static string NameFor(string userSid) =>
        "HighTemplar.Surface.v1." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(userSid)))[..16].ToLowerInvariant();

    public void Start() => loop = Task.Run(() => AcceptLoop(stop.Token));

    async Task AcceptLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                // Two instances: one serving, one listening, so a new surface can always connect and replace the old one.
                // Explicit buffers: on Windows the default is unbuffered, so a write blocks until the client reads and a slow surface would stall every notification.
                pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 2, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 65536, 65536);
                trace?.Invoke("listening");
                await pipe.WaitForConnectionAsync(ct);
                var conn = new Connection(pipe, CancellationTokenSource.CreateLinkedTokenSource(ct));
                pipe = null; // owned by the connection now
                Connection? old;
                lock (sessionGate) { old = current; current = conn; }
                if (old is not null) { trace?.Invoke("replaced previous surface"); old.Cancel(); }
                conn.Task = Task.Run(() => RunAsync(conn));
            }
            catch (OperationCanceledException) { break; }
            catch (IOException e) { trace?.Invoke($"pipe io error: {e.Message}"); try { await Task.Delay(250, ct); } catch (OperationCanceledException) { break; } }
            catch (ObjectDisposedException) { }
            finally { if (pipe is not null) await pipe.DisposeAsync(); }
        }
    }

    async Task RunAsync(Connection c)
    {
        try { await Serve(c, c.Cts.Token); }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        finally
        {
            lock (sessionGate) { if (current == c) current = null; }
            c.Endpoint = null; c.Writer = null;
            c.Dispose();
            trace?.Invoke("disconnected");
        }
    }

    async Task Serve(Connection c, CancellationToken ct)
    {
        var ep = createEndpoint();
        c.Endpoint = ep;
        c.Writer = new StreamWriter(c.Pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
        trace?.Invoke("connected");
        await foreach (string line in ReadLinesAsync(c.Pipe, ct))
        {
            var req = SurfaceMessage.TryParse(line);
            if (req is null)
            {
                await SendAsync(c, new(1, "res", "", "error", false, new System.Text.Json.Nodes.JsonObject { ["ok"] = false, ["code"] = "bad_request" }), ct);
                continue;
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await c.Order.WaitAsync(ct);
            try
            {
                var res = await ep.HandleAsync(req, ct);
                await SendAsync(c, res, ct);
                await DrainCoreAsync(c, ct);
            }
            finally { c.Order.Release(); }
            trace?.Invoke($"handled {req.Name} {sw.ElapsedMilliseconds}ms");
        }
    }

    static async IAsyncEnumerable<string> ReadLinesAsync(Stream s, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var buf = new byte[4096];
        var line = new MemoryStream();
        while (true)
        {
            int n = await s.ReadAsync(buf, ct);
            if (n == 0) yield break;
            for (int i = 0; i < n; i++)
            {
                if (buf[i] == (byte)'\n') { yield return Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length); line.SetLength(0); }
                else
                {
                    line.WriteByte(buf[i]);
                    if (line.Length > SurfaceMessage.MaxBytes) yield break; // oversized: drop the connection
                }
            }
        }
    }

    Connection? Active() { lock (sessionGate) return current; }

    /// <summary>Call when the active text or a view changes so a subscribed surface gets fresh views.</summary>
    public async Task NotifyChangedAsync(CancellationToken ct = default)
    {
        if (Active() is not { Endpoint: { } ep } c) return;
        ep.Refresh();
        await DrainAsync(c, ct);
    }

    /// <summary>Contract section 8 events a host raises outside a request. Dropped when no surface is connected.</summary>
    public async Task PublishToastAsync(string text, string severity = "info", int ttlMs = 3000, CancellationToken ct = default)
    {
        if (Active() is not { Endpoint: { } ep } c) return;
        ep.Toast(text, severity, ttlMs);
        await DrainAsync(c, ct);
    }

    public async Task PublishFailureAsync(string code, CancellationToken ct = default)
    {
        if (Active() is not { Endpoint: { } ep } c) return;
        ep.Failure(code);
        await DrainAsync(c, ct);
    }

    async Task DrainAsync(Connection c, CancellationToken ct)
    {
        await c.Order.WaitAsync(ct);
        try { await DrainCoreAsync(c, ct); }
        finally { c.Order.Release(); }
    }

    async Task DrainCoreAsync(Connection c, CancellationToken ct)
    {
        var ep = c.Endpoint;
        while (ep is not null && ep.Pending.TryDequeue(out var m)) await SendAsync(c, m, ct);
    }

    async Task SendAsync(Connection c, SurfaceMessage m, CancellationToken ct)
    {
        var w = c.Writer;
        if (w is null) return;
        string line = m.ToLine();
        await c.WriteGate.WaitAsync(ct);
        try { await w.WriteLineAsync(line.AsMemory(), ct); trace?.Invoke($"{m.Kind} {m.Name} {line.Length}B"); }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        finally { c.WriteGate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (Active() is { Endpoint: { } ep } c)
            {
                using var brief = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
                ep.Stopping();
                await DrainAsync(c, brief.Token);
            }
        }
        catch (Exception) { }
        stop.Cancel();
        Connection? last; lock (sessionGate) last = current;
        last?.Cancel();
        if (loop is not null) { try { await loop; } catch (Exception) { } }
        if (last?.Task is not null) { try { await last.Task; } catch (Exception) { } }
        stop.Dispose();
    }
}
