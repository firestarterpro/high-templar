using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using HighTemplar.Engine;

// Client probe against the RUNNING High Templar app on the production pipe. Prints message names, kinds, shapes and sizes only:
// transcript text (lens cells, takes previews) is never printed or logged.
string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
string name = SurfacePipeServer.NameFor(sid);
int pass = 0, fail = 0;
void Check(string n, bool ok, string note = "") { if (ok) pass++; else fail++; Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {n}{(note.Length > 0 ? "  (" + note + ")" : "")}"); }

await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
var sw = System.Diagnostics.Stopwatch.StartNew();
using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
try { await client.ConnectAsync(5000, cts.Token); }
catch (Exception e) { Console.WriteLine($"FAIL  could not connect to {name}: {e.GetType().Name}. Is the app running?"); return 1; }
Check("connect to the running app's pipe", true, $"{sw.ElapsedMilliseconds} ms");
var reader = new StreamReader(client, new UTF8Encoding(false));
var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
var events = new List<SurfaceMessage>();
int n = 0;
async Task<SurfaceMessage> Call(string intent, JsonObject? body = null)
{
    string id = "p-" + (++n);
    await writer.WriteLineAsync(new SurfaceMessage(1, "req", id, intent, false, body ?? new()).ToLine());
    while (true)
    {
        var m = SurfaceMessage.TryParse((await reader.ReadLineAsync(cts.Token))!)!;
        if (m.Kind == "res" && m.Id == id) return m;
        if (m.Kind == "evt") events.Add(m);
    }
}
static bool Ok(SurfaceMessage m) => m.Body?["ok"]?.GetValue<bool>() == true;

var hello = await Call("hello", new() { ["client"] = "surface-probe", ["contract"] = new JsonObject { ["major"] = 1, ["minor"] = 0 }, ["surface"] = new JsonObject { ["rows"] = 3, ["cols"] = 3 } });
Check("hello accepted", Ok(hello));
var intents = hello.Body!["intents"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
Check("hello.intents include host intents (G7)", intents.Contains("record.toggle") && intents.Contains("mode.select") && intents.Contains("privacy.toggle"), string.Join(",", intents.Where(i => !i.StartsWith("selection") && !i.StartsWith("view") && i != "hello" && i != "ping" && i != "lens.page")));

foreach (string view in new[] { "service", "session", "modes", "takes", "usage", "lens", "selection" })
{
    var r = await Call("view.subscribe", new() { ["view"] = view });
    string keys = string.Join(",", r.Body!.AsObject().Select(kv => kv.Key));
    bool unavailable = r.Body["available"]?.GetValue<bool>() == false;
    Check($"subscribe {view} returns a snapshot (G1)", Ok(r) && !unavailable || view is "lens" or "selection", $"sensitive={r.Sensitive} keys=[{keys}]");
}
var modes = await Call("mode.list");
Check("mode.list intent answers with the ring", modes.Body?["modes"]?.AsArray().Count > 0, $"{modes.Body?["modes"]?.AsArray().Count} modes");
var ping = await Call("ping"); Check("ping", Ok(ping));

var p0 = await Call("view.subscribe", new() { ["view"] = "session" });
bool before = p0.Body!["privacyBlank"]?.GetValue<bool>() ?? false;
events.Clear();
var tog = await Call("privacy.toggle");
bool after = tog.Body!["privacyBlank"]!.GetValue<bool>();
Check("privacy.toggle flips the setting (G5)", after != before);
await Task.Delay(500);
using (var short1 = new CancellationTokenSource(1500)) { try { while (!events.Any(e => e.Name == "view.changed" && e.Body!["view"]!.GetValue<string>() == "session")) { var m = SurfaceMessage.TryParse((await reader.ReadLineAsync(short1.Token))!)!; if (m.Kind == "evt") events.Add(m); } } catch (OperationCanceledException) { } }
Check("session view.changed pushed after the change (G1)", events.Any(e => e.Name == "view.changed" && e.Body!["view"]!.GetValue<string>() == "session"), string.Join(",", events.Select(e => e.Name).Distinct()));
await Call("privacy.set", new() { ["on"] = before }); // restore the owner's setting
Console.WriteLine($"\n{pass} passed, {fail} failed (no transcript text printed)");
return fail == 0 ? 0 : 2;
