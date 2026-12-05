using System.Text.Json;
using System.Text.Json.Nodes;

namespace HighTemplar.Engine;

/// <summary>Wire envelope (contract section 3). Names and shapes follow docs/contracts/logi-surface-v1.md.</summary>
public sealed record SurfaceMessage(int V, string Kind, string Id, string Name, bool Sensitive, JsonNode? Body, string? Corr = null)
{
    public const int MaxBytes = 64 * 1024;
    static readonly JsonSerializerOptions Opts = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    public string ToLine() => JsonSerializer.Serialize(this, Opts);

    public static SurfaceMessage? TryParse(string line)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(line) > MaxBytes) return null;
        try
        {
            var m = JsonSerializer.Deserialize<SurfaceMessage>(line, Opts);
            return m is { Kind.Length: > 0, Name.Length: > 0 } ? m : null;
        }
        catch (JsonException) { return null; }
    }

    public static SurfaceMessage Response(SurfaceMessage req, bool ok, JsonObject? body = null, string? code = null, string? message = null, bool sensitive = false)
    {
        var b = body ?? new JsonObject();
        b["ok"] = ok;
        if (code is not null) b["code"] = code;
        if (message is not null) b["message"] = message;
        return new(1, "res", req.Id, req.Name, sensitive, b, req.Corr);
    }

    public static SurfaceMessage Event(string name, JsonObject body, bool sensitive = false) => new(1, "evt", "s-" + Guid.NewGuid().ToString("N")[..8], name, sensitive, body);
}

public static class SurfaceCodes
{
    public static string Of(ReasonCode r) => r switch
    {
        ReasonCode.None => "ok",
        ReasonCode.StaleSelection => "stale_selection",
        ReasonCode.UnsupportedIntent => "unsupported",
        ReasonCode.VersionMismatch => "version_mismatch",
        ReasonCode.TargetProtectedField => "protected_target",
        ReasonCode.DailyCapReached or ReasonCode.ProviderLimitReached => "cap_reached",
        ReasonCode.TranscriptNotFound or ReasonCode.EmptyTranscript => "not_found",
        ReasonCode.ProviderNotConfigured or ReasonCode.ProviderUnavailable or ReasonCode.ResearchUnavailable => "unavailable",
        _ => "internal"
    };
}

/// <summary>What High Templar offers a surface. The text source and actions are the only doors to transcript content.</summary>
public sealed record SurfaceText(TextRef Ref, string Text, bool Live, bool Protected);

public interface ISurfaceHost
{
    SurfaceText? Active();
    SurfaceText? Find(Guid transcriptId, string field);
    bool PrivacyBlank { get; }
    /// <summary>Copy or insert follow the normal insertion and clipboard policy. Never called with text from a surface.</summary>
    Task<InsertionResult> CopyAsync(string text, CancellationToken ct);
    Task<InsertionResult> InsertAsync(string text, Guid transcriptId, CancellationToken ct);
    /// <summary>Everything outside the lens (record.toggle, mode.select, app.open, ...). Return null for "not supported".</summary>
    Task<JsonObject?> HandleIntentAsync(string name, JsonObject body, CancellationToken ct);
    DerivedStore Derived { get; }
    /// <summary>Intents the host handles in <see cref="HandleIntentAsync"/>, advertised in hello (contract G7).</summary>
    IReadOnlyList<string> HostIntents => [];
    /// <summary>Snapshot body for the session, modes, takes and usage views (contract section 6). Null means not available yet.</summary>
    JsonObject? ViewSnapshot(string view) => null;
    /// <summary>Privacy blank: metadata only to every surface (contract section 9).</summary>
    void SetPrivacyBlank(bool on) { }
}

/// <summary>Keeps derived texts in memory only; they are previews until the owner accepts one in Command Center.</summary>
public sealed class DerivedStore
{
    readonly Dictionary<string, (Guid Transcript, string Text)> items = [];
    public string Add(Guid transcript, Guid derivedId, string text) { string f = "derived:" + derivedId.ToString("N")[..8]; items[f] = (transcript, text); return f; }
    public string? Get(Guid transcript, string field) => items.TryGetValue(field, out var v) && v.Transcript == transcript ? v.Text : null;
    public void Clear() => items.Clear();
}

/// <summary>
/// Server side of one surface connection. Transport independent: feed it parsed requests and send what it returns and what
/// <see cref="Pending"/> collects. Transcript text appears only in <c>lens</c> bodies and selection actions, always marked sensitive.
/// </summary>
public sealed class SurfaceEndpoint(ISurfaceHost host, ISelectedChunkEditor editor, string serverVersion = "2.0.0", bool allowRange = true)
{
    public const int Major = 1, Minor = 0;
    static readonly string[] Views = ["service", "session", "modes", "takes", "lens", "selection", "usage"];
    static readonly string[] OwnIntents =
    [
        "hello", "ping", "view.subscribe", "view.unsubscribe", "lens.page", "selection.set", "selection.step", "selection.extend",
        "selection.collapse", "selection.copy", "selection.insert", "selection.transform", "selection.open", "privacy.set", "privacy.toggle"
    ];
    static readonly HashSet<string> SensitiveViews = ["takes", "lens"];
    readonly Dictionary<string, string> lastViews = [];

    readonly HashSet<string> subscribed = [];
    LensSession? lens;
    volatile bool greeted;
    // One request or refresh at a time: the pipe thread (requests) and the app threads (Refresh after a state change) share the lens,
    // the subscription set and the last-view cache, none of which are thread safe.
    readonly SemaphoreSlim gate = new(1, 1);

    public bool Greeted => greeted;
    public bool VersionMismatch { get; private set; }
    /// <summary>Events produced outside a request (text changed, selection moved). The transport drains this.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<SurfaceMessage> Pending { get; } = new();

    public Dictionary<string, bool> Capabilities => new()
    {
        ["lens.grid"] = true, ["lens.focus"] = false, ["selection.range"] = allowRange, ["pack.set"] = false, ["record.hold"] = false,
        // True partial (in-speech) transcription is not built: text appears only after a completed pause or segment (contract 5.2).
        ["transcript.partial"] = false
    };

    public async Task<SurfaceMessage> HandleAsync(SurfaceMessage req, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { return await HandleCoreAsync(req, ct); }
        finally { gate.Release(); }
    }

    async Task<SurfaceMessage> HandleCoreAsync(SurfaceMessage req, CancellationToken ct)
    {
        if (req.Kind != "req") return SurfaceMessage.Response(req, false, code: "bad_request", message: "Expected a request.");
        if (req.Name == "ping") return SurfaceMessage.Response(req, true);
        if (req.Name == "hello")
        {
            try { return Hello(req); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { return SurfaceMessage.Response(req, false, code: "internal", message: "Request failed."); }
        }
        if (VersionMismatch) return SurfaceMessage.Response(req, false, code: "version_mismatch", message: "High Templar needs update.");
        if (!greeted) return SurfaceMessage.Response(req, false, code: "bad_request", message: "hello is required first.");
        var body = req.Body as JsonObject ?? new JsonObject();
        try
        {
            switch (req.Name)
            {
                case "view.subscribe":
                {
                    string view = Str(body, "view");
                    if (!Views.Contains(view)) return SurfaceMessage.Response(req, false, code: "unsupported");
                    subscribed.Add(view);
                    if (view is "lens" or "selection") return Snapshot(req, view);
                    var vb = ViewBody(view);
                    lastViews[view] = vb.ToJsonString();
                    return SurfaceMessage.Response(req, true, vb, sensitive: SensitiveViews.Contains(view));
                }
                case "view.unsubscribe":
                    subscribed.Remove(Str(body, "view"));
                    lastViews.Remove(Str(body, "view"));
                    return SurfaceMessage.Response(req, true);
                case "lens.page":
                    if (!TryInt(body, "delta", out int pageDelta)) return BadRequest(req, "delta must be a whole number.");
                    return Mutate(req, l => l.PageBy(pageDelta), emitSelection: false);
                case "selection.set":
                    return Mutate(req, l => l.Set(Str(body, "chunkId"), ExpectedRef(body)), emitSelection: true);
                case "selection.step":
                    if (!TryInt(body, "delta", out int stepDelta)) return BadRequest(req, "delta must be a whole number.");
                    return Mutate(req, l => l.Step(stepDelta), emitSelection: true);
                case "selection.extend": return Mutate(req, l => l.Extend(Str(body, "chunkId")), emitSelection: true);
                case "selection.collapse": return Mutate(req, l => l.Collapse(), emitSelection: true);
                case "selection.copy": return await Act(req, copy: true, ct);
                case "selection.insert": return await Act(req, copy: false, ct);
                case "selection.transform":
                {
                    // The contract names the mode; a surface may send its numeric id (a number or numeric text). Either resolves to the mode name.
                    // Anything else non-empty is free-text instruction, as before.
                    string mode = Str(body, "mode");
                    if (mode.Length > 0 && IsWholeNumber(mode))
                    {
                        if (ModeName(mode) is not { } named) return BadRequest(req, "Unknown mode.");
                        mode = named;
                    }
                    return await TransformAsync(req, mode.Length > 0 ? mode : Str(body, "instruction"), ct);
                }
                case "privacy.set":
                case "privacy.toggle":
                {
                    bool on = host.PrivacyBlank;
                    if (req.Name == "privacy.toggle") on = !on;
                    else if (body["on"] is not null && !TryBool(body["on"], out on)) return BadRequest(req, "on must be true or false.");
                    host.SetPrivacyBlank(on);
                    if (subscribed.Contains("lens") && lens is { HasText: true }) Pending.Enqueue(LensEvent());
                    return SurfaceMessage.Response(req, true, new JsonObject { ["privacyBlank"] = host.PrivacyBlank });
                }
                case "selection.highlight":
                    return SurfaceMessage.Response(req, false, code: "unavailable", message: "Highlight is not available yet."); // contract 7: never a silent no-op
                case "selection.open":
                {
                    var r = await host.HandleIntentAsync("app.open", body, ct);
                    return FromHost(req, r);
                }
                default:
                {
                    var r = await host.HandleIntentAsync(req.Name, body, ct);
                    return FromHost(req, r);
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return SurfaceMessage.Response(req, false, code: "internal", message: "Request failed."); }
    }

    /// <summary>A host answer of <c>ok:false</c> (with a <c>reason</c> that is a contract code) is an error response, not a success that happens to say no.</summary>
    static SurfaceMessage FromHost(SurfaceMessage req, JsonObject? r)
    {
        if (r is null) return SurfaceMessage.Response(req, false, code: "unsupported");
        if (r["ok"] is JsonValue v && v.TryGetValue<bool>(out var ok) && !ok)
        {
            string code = r["reason"] is JsonValue rv && rv.TryGetValue<string>(out var rs) && rs.Length > 0 ? rs : "bad_request";
            r.Remove("ok"); r.Remove("reason");
            return SurfaceMessage.Response(req, false, r, code: code, message: "Request failed.");
        }
        return SurfaceMessage.Response(req, true, r);
    }

    SurfaceMessage Hello(SurfaceMessage req)
    {
        var b = req.Body as JsonObject;
        if (!TryInt(b?["contract"] as JsonObject, "major", out int major)) return BadRequest(req, "contract.major must be a whole number.");
        if (major != Major)
        {
            VersionMismatch = true;
            return SurfaceMessage.Response(req, false, new JsonObject { ["contract"] = new JsonObject { ["major"] = Major, ["minor"] = Minor } },
                "version_mismatch", "High Templar needs update.");
        }
        var s = b?["surface"] as JsonObject;
        if (!TryClamp(s, "rows", 3, 1, 8, out int rows) || !TryClamp(s, "cols", 3, 1, 8, out int cols)
            || !TryClamp(s, "maxCharsPerTile", 34, 8, 200, out int chars) || !TryClamp(s, "maxLines", 3, 1, 8, out int lines))
            return BadRequest(req, "surface metrics must be whole numbers.");
        var metrics = new SurfaceMetrics(rows, cols, chars, lines);
        VersionMismatch = false; greeted = true; subscribed.Clear();
        if (lens is null) lens = new(metrics, allowRange); else lens.Relayout(metrics);
        var caps = new JsonObject(); foreach (var (k, v) in Capabilities) caps[k] = v;
        return SurfaceMessage.Response(req, true, new JsonObject
        {
            ["contract"] = new JsonObject { ["major"] = Major, ["minor"] = Minor },
            ["server"] = "high-templar", ["serverVersion"] = serverVersion,
            ["views"] = new JsonArray(Views.Select(v => (JsonNode)v).ToArray()),
            ["intents"] = new JsonArray(OwnIntents.Concat(host.HostIntents).Distinct().Select(v => (JsonNode)v).ToArray()),
            ["capabilities"] = caps,
            ["limits"] = new JsonObject { ["maxRecent"] = 3, ["previewChars"] = 24 }
        });
    }

    static SurfaceMessage BadRequest(SurfaceMessage req, string message) => SurfaceMessage.Response(req, false, code: "bad_request", message: message);

    // Tolerant readers. A wrong JSON type is a bad request from the surface, never an exception that surfaces as "internal".
    // Whole numbers are accepted as JSON numbers or as numeric text ("13"); text is accepted as a string or a number.

    /// <summary>True when the key is absent (value 0) or holds a whole number or numeric text; false when it holds anything else.</summary>
    static bool TryInt(JsonObject? b, string k, out int value) => TryInt(b?[k], out value, absent: 0);

    static bool TryInt(JsonNode? n, out int value, int absent)
    {
        value = absent;
        if (n is null) return true;
        if (n is not JsonValue v) return false;
        string? literal = v.GetValueKind() switch
        {
            JsonValueKind.Number => v.ToJsonString(),
            JsonValueKind.String => v.TryGetValue<string>(out var text) ? text : null,
            _ => null
        };
        if (literal is not null && double.TryParse(literal, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)
            && d == Math.Floor(d) && !double.IsInfinity(d))
        {
            value = (int)Math.Clamp(d, int.MinValue, int.MaxValue);
            return true;
        }
        return false;
    }

    static bool TryClamp(JsonObject? o, string k, int def, int lo, int hi, out int value)
    {
        bool ok = TryInt(o?[k], out value, def);
        value = Math.Clamp(value, lo, hi);
        return ok;
    }

    static bool TryBool(JsonNode? n, out bool value)
    {
        value = false;
        if (n is not JsonValue v) return false;
        switch (v.GetValueKind())
        {
            case JsonValueKind.True: value = true; return true;
            case JsonValueKind.False: return true;
            case JsonValueKind.String: return v.TryGetValue<string>(out var text) && bool.TryParse(text, out value);
            default: return false;
        }
    }

    /// <summary>Never throws: absent or structured values read as empty, a number or boolean reads as its text.</summary>
    static string Str(JsonObject b, string k)
    {
        if (b[k] is not JsonValue v) return "";
        return v.GetValueKind() switch
        {
            JsonValueKind.String => v.TryGetValue<string>(out var s) ? s : "",
            JsonValueKind.Number => v.ToJsonString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => ""
        };
    }

    static bool IsWholeNumber(string text) => int.TryParse(text, out _);

    /// <summary>The visible mode whose numeric id is <paramref name="id"/>, by name; null for an id that is not a selectable mode.</summary>
    static string? ModeName(string id) =>
        int.TryParse(id, out var n) ? ModeCatalog.Visible.FirstOrDefault(m => (int)m.Mode == n)?.Name : null;

    static TextRef? ExpectedRef(JsonObject b)
    {
        if (b["textRef"] is not JsonObject t || !Guid.TryParse(Str(t, "transcriptId"), out var id)) return null;
        return new(id, Str(t, "field"), Str(t, "version"));
    }

    /// <summary>Bring the lens up to date with the host's active text. Returns true when something changed.</summary>
    public bool Refresh()
    {
        if (!greeted) return false;
        gate.Wait();
        try { return RefreshCore(); }
        finally { gate.Release(); }
    }

    bool RefreshCore()
    {
        if (!greeted) return false;
        bool changed = RefreshLens();
        return RefreshViews() || changed;
    }

    bool RefreshLens()
    {
        if (lens is null) return false;
        var t = host.Active();
        if (t is null) return false;
        if (t.Ref == lens.HostRef && lens.HasText)
        {
            // Same text: only its attributes can have changed. Live (the rewrite finished, was cancelled or failed) and Protected (the take
            // gained a protected refusal after it was shown) are not part of the text ref, so they are compared here and republished.
            if (lens.Live == t.Live && lens.Protected == t.Protected) return false;
            bool flipped = lens.Protected != t.Protected;
            lens.SetFlags(t.Live, t.Protected);
            if (subscribed.Contains("lens")) Pending.Enqueue(LensEvent());
            // A protected flip re-cuts the text into one masked chunk, so the chunk ids the surface selected no longer exist.
            if (flipped && subscribed.Contains("selection") && lens.Selection is not null) Pending.Enqueue(SelectionEvent());
            return true;
        }
        lens.Load(t.Ref, t.Text, t.Live, t.Protected);
        if (subscribed.Contains("lens")) Pending.Enqueue(LensEvent());
        if (subscribed.Contains("selection") && lens.Selection is not null) Pending.Enqueue(SelectionEvent());
        return true;
    }

    /// <summary>Publishes a full snapshot for every subscribed non-lens view whose content changed (contract G1).</summary>
    bool RefreshViews()
    {
        bool any = false;
        foreach (string view in subscribed.Where(v => v is not ("lens" or "selection")).ToList())
        {
            var body = ViewBody(view);
            string json = body.ToJsonString();
            if (lastViews.TryGetValue(view, out var prev) && prev == json) continue;
            lastViews[view] = json;
            Pending.Enqueue(SurfaceMessage.Event("view.changed", new JsonObject { ["view"] = view, ["body"] = body }, SensitiveViews.Contains(view)));
            any = true;
        }
        return any;
    }

    JsonObject ViewBody(string view) => view == "service"
        ? new JsonObject { ["available"] = true, ["contract"] = new JsonObject { ["major"] = Major, ["minor"] = Minor }, ["serverVersion"] = serverVersion }
        : host.ViewSnapshot(view) ?? new JsonObject { ["available"] = false };

    /// <summary>Short status text for the surface; never transcript text (contract section 8).</summary>
    public void Toast(string text, string severity = "info", int ttlMs = 3000)
    {
        if (greeted) Pending.Enqueue(SurfaceMessage.Event("toast", new JsonObject { ["text"] = text, ["severity"] = severity, ["ttlMs"] = ttlMs }));
    }

    public void Failure(string code)
    {
        if (greeted) Pending.Enqueue(SurfaceMessage.Event("failure", new JsonObject { ["code"] = code }));
    }

    public void Stopping()
    {
        if (greeted) Pending.Enqueue(SurfaceMessage.Event("service.stopping", new JsonObject()));
    }

    SurfaceMessage Snapshot(SurfaceMessage req, string view)
    {
        RefreshCore();
        return view == "lens" ? SurfaceMessage.Response(req, true, LensBody(), sensitive: true) : SurfaceMessage.Response(req, true, SelectionBody());
    }

    SurfaceMessage Mutate(SurfaceMessage req, Func<LensSession, ReasonCode> op, bool emitSelection)
    {
        RefreshCore();
        if (lens is null || !lens.HasText) return SurfaceMessage.Response(req, false, code: "not_found");
        var r = op(lens);
        if (r != ReasonCode.None)
        {
            var body = SelectionBody(); // nearest equivalent, so the surface can re-render
            return SurfaceMessage.Response(req, false, body, SurfaceCodes.Of(r), "Selection is out of date or unsupported.");
        }
        if (subscribed.Contains("lens")) Pending.Enqueue(LensEvent());
        if (subscribed.Contains("selection") || emitSelection) Pending.Enqueue(SelectionEvent());
        return SurfaceMessage.Response(req, true, SelectionBody());
    }

    SurfaceMessage LensEvent() => SurfaceMessage.Event("view.changed", new JsonObject { ["view"] = "lens", ["body"] = LensBody() }, sensitive: true);
    SurfaceMessage SelectionEvent() => SurfaceMessage.Event("selection.changed", SelectionBody());

    JsonObject LensBody()
    {
        var p = lens!.Page(host.PrivacyBlank); // the protected flag was bound to this text when it was loaded; a protected text is one masked cell on one page
        return new JsonObject
        {
            ["textRef"] = RefNode(p.TextRef), ["layout"] = p.Layout, ["rows"] = p.Rows, ["cols"] = p.Cols,
            ["pageIndex"] = p.PageIndex, ["pageCount"] = p.PageCount, ["chunkCount"] = p.ChunkCount,
            ["hasPrevious"] = p.HasPrevious, ["hasNext"] = p.HasNext, ["live"] = p.Live, ["protected"] = lens.Protected,
            ["cells"] = new JsonArray(p.Cells.Select(c => (JsonNode)new JsonObject
            {
                ["r"] = c.R, ["c"] = c.C, ["chunkId"] = c.ChunkId, ["index"] = c.Index, ["text"] = c.Text, ["truncated"] = c.Truncated,
                ["role"] = c.Role, ["continuesFromPrevious"] = c.ContinuesFromPrevious, ["continuesToNext"] = c.ContinuesToNext
            }).ToArray())
        };
    }

    JsonObject SelectionBody()
    {
        var s = lens?.Selection;
        if (s is null) return new JsonObject { ["selected"] = false };
        return new JsonObject
        {
            ["selected"] = true, ["textRef"] = RefNode(s.TextRef), ["anchorChunkId"] = s.AnchorChunkId, ["activeChunkId"] = s.ActiveChunkId,
            ["startIndex"] = s.StartIndex, ["endIndex"] = s.EndIndex, ["chunkCount"] = s.ChunkCount
        };
    }

    static JsonObject RefNode(TextRef r) => new() { ["transcriptId"] = r.TranscriptId.ToString(), ["field"] = r.Field, ["version"] = r.Version };

    async Task<SurfaceMessage> Act(SurfaceMessage req, bool copy, CancellationToken ct)
    {
        RefreshCore();
        string? text = lens?.SelectedText();
        var active = host.Active();
        if (text is null || active is null) return SurfaceMessage.Response(req, false, code: "not_found");
        // A protected take is never inserted anywhere from a surface; copying it on this PC stays an explicit owner action.
        if ((lens!.Protected || active.Protected) && !copy) return SurfaceMessage.Response(req, false, code: "protected_target", message: "Protected target.");
        var r = copy ? await host.CopyAsync(text, ct) : await host.InsertAsync(text, lens!.TextRef.TranscriptId, ct);
        Pending.Enqueue(SurfaceMessage.Event("insertion.result", new JsonObject { ["outcome"] = r.Outcome.ToString(), ["reason"] = r.Reason.ToString() }));
        return SurfaceMessage.Response(req, r.Outcome is InsertionOutcome.Confirmed or InsertionOutcome.CopiedOnly or InsertionOutcome.Unconfirmed,
            new JsonObject { ["outcome"] = r.Outcome.ToString(), ["reason"] = r.Reason.ToString() });
    }

    async Task<SurfaceMessage> TransformAsync(SurfaceMessage req, string instruction, CancellationToken ct)
    {
        RefreshCore();
        var chunk = lens?.SelectedChunkRef;
        string? text = lens?.SelectedText();
        var active = host.Active();
        if (chunk is null || text is null || active is null) return SurfaceMessage.Response(req, false, code: "not_found");
        // A protected take's words never reach the chunk editor, and so never a rewrite provider: refuse here, before any call.
        if (lens!.Protected || active.Protected) return SurfaceMessage.Response(req, false, code: "protected_target", message: "Protected target.");
        var res = await editor.EditAsync(new(chunk.Value, text, instruction), new TargetInfo(), ct);
        if (!res.Ok) return SurfaceMessage.Response(req, false, code: SurfaceCodes.Of(res.Reason), message: "Transform unavailable.");
        string field = host.Derived.Add(lens!.TextRef.TranscriptId, res.Version!.Id, res.Version.Text);
        var dref = TextRef.For(lens.TextRef.TranscriptId, field, res.Version.Text);
        return SurfaceMessage.Response(req, true, new JsonObject { ["textRef"] = RefNode(dref), ["text"] = res.Version.Text }, sensitive: true);
    }
}
