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
    SurfaceEndpoint? endpoint;
    StreamWriter? writer;
    readonly SemaphoreSlim writeGate = new(1, 1);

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
                pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 65536, 65536);
                // Explicit buffers: on Windows the default is unbuffered, so a write blocks until the client reads and a slow surface would stall every notification.
                await pipe.WaitForConnectionAsync(ct);
                await Serve(pipe, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            finally { writer = null; endpoint = null; if (pipe is not null) await pipe.DisposeAsync(); }
        }
    }

    async Task Serve(NamedPipeServerStream pipe, CancellationToken ct)
    {
        var ep = createEndpoint();
        endpoint = ep;
        writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
        trace?.Invoke("connected");
        await foreach (string line in ReadLinesAsync(pipe, ct))
        {
            var req = SurfaceMessage.TryParse(line);
            if (req is null)
            {
                await SendAsync(new(1, "res", "", "error", false, new System.Text.Json.Nodes.JsonObject { ["ok"] = false, ["code"] = "bad_request" }), ct);
                continue;
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var res = await ep.HandleAsync(req, ct);
            await SendAsync(res, ct);
            await DrainAsync(ct);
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

    /// <summary>Call when the active text changes so a subscribed surface gets fresh views.</summary>
    public async Task NotifyChangedAsync(CancellationToken ct = default)
    {
        if (endpoint is null) return;
        endpoint.Refresh();
        await DrainAsync(ct);
    }

    /// <summary>Contract section 8 events a host raises outside a request. Dropped when no surface is connected.</summary>
    public async Task PublishToastAsync(string text, string severity = "info", int ttlMs = 3000, CancellationToken ct = default)
    {
        endpoint?.Toast(text, severity, ttlMs);
        await DrainAsync(ct);
    }

    public async Task PublishFailureAsync(string code, CancellationToken ct = default)
    {
        endpoint?.Failure(code);
        await DrainAsync(ct);
    }

    async Task DrainAsync(CancellationToken ct)
    {
        var ep = endpoint;
        while (ep is not null && ep.Pending.TryDequeue(out var m)) await SendAsync(m, ct);
    }

    async Task SendAsync(SurfaceMessage m, CancellationToken ct)
    {
        var w = writer;
        if (w is null) return;
        string line = m.ToLine();
        await writeGate.WaitAsync(ct);
        try { await w.WriteLineAsync(line.AsMemory(), ct); trace?.Invoke($"{m.Kind} {m.Name} {line.Length}B"); }
        catch (IOException) { }
        finally { writeGate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            using var brief = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            endpoint?.Stopping();
            await DrainAsync(brief.Token);
        }
        catch (Exception) { }
        stop.Cancel();
        if (loop is not null) { try { await loop; } catch (Exception) { } }
        stop.Dispose();
    }
}
