using System.Text.Json.Nodes;
using HighTemplar.Engine;

namespace HighTemplar.Application;

/// <summary>
/// The real <see cref="ISurfaceHost"/>: what High Templar offers a control surface (Logi Cool J). Views come from the same services
/// the Command Center uses. Transcript text leaves only through <see cref="Active"/> (lens cells) and the takes preview, which the
/// endpoint marks sensitive. <see cref="Changed"/> fires on a dictation state change or a finished take so the pipe can publish.
/// </summary>
public sealed class SurfaceHostAdapter : ISurfaceHost
{
    const int PreviewChars = 24;
    readonly ProtectedRefIssuer protectedRefs = new();
    readonly DictationService dictation;
    readonly RecentTranscripts recent;
    readonly ITranscriptStore store;
    readonly IUsageMeter meter;
    readonly ISettingsSource settings;
    readonly IInsertionService insertion;
    readonly ITargetService targets;
    readonly IClock clock;
    readonly Action<string?> openApp;
    readonly Action openLogs;
    readonly TranscriptUseCases? transcripts;
    Guid? pinned;
    readonly object gate = new();
    IReadOnlyList<Transcript> takes = [];
    ReasonCode lastFailure = ReasonCode.None;
    long reloadRequested, reloadApplied;

    public event Action? Changed;

    public SurfaceHostAdapter(DictationService dictation, RecentTranscripts recent, ITranscriptStore store, IUsageMeter meter, ISettingsSource settings,
        IInsertionService insertion, ITargetService targets, IClock clock, Action<string?> openApp, Action openLogs, TranscriptUseCases? transcripts = null)
    {
        this.transcripts = transcripts;
        this.dictation = dictation; this.recent = recent; this.store = store; this.meter = meter; this.settings = settings;
        this.insertion = insertion; this.targets = targets; this.clock = clock; this.openApp = openApp; this.openLogs = openLogs;
        dictation.StateChanged += c =>
        {
            // A take's raw text is already durable when it enters Transforming: load it now so the surface shows it (live) instead of the previous take.
            if (c.To is DictationState.Transforming) _ = ReloadAsync();
            Changed?.Invoke();
        };
        dictation.TakeCompleted += t =>
        {
            pinned = null; // a new take always becomes the one shown
            lastFailure = t.Outcome is TakeOutcome.Failed or TakeOutcome.Held ? t.Reason : ReasonCode.None;
            _ = ReloadAsync();
        };
        _ = ReloadAsync();
    }

    async Task ReloadAsync()
    {
        // Reloads overlap (a state change and a finished take both ask for one). Only the newest request may replace the list, so a slow
        // older read can never put a stale list back.
        long mine = Interlocked.Increment(ref reloadRequested);
        try { var list = await recent.ListAsync(); lock (gate) { if (mine > reloadApplied) { reloadApplied = mine; takes = list; } } }
        catch (Exception) { /* a failed read leaves the previous list; the surface never sees an error with text */ }
        Changed?.Invoke();
    }

    public bool PrivacyBlank { get; private set; }
    public void SetPrivacyBlank(bool on) { PrivacyBlank = on; Changed?.Invoke(); }
    public DerivedStore Derived { get; } = new();

    public IReadOnlyList<string> HostIntents =>
        transcripts is null
            ? ["record.toggle", "mode.list", "mode.select", "mode.step", "transcript.recent.list", "transcript.select", "transcript.copy", "transcript.insert", "app.open", "logs.open"]
            : ["record.toggle", "mode.list", "mode.select", "mode.step", "transcript.recent.list", "transcript.select", "transcript.transform", "transcript.copy", "transcript.insert", "app.open", "logs.open"];

    /// <summary>
    /// A take dictated at, or refused for, a password or protected field shows bullets, never the words (<see cref="Transcript.IsProtected"/>,
    /// the one predicate every path asks). The sticky flag is set at the first save, so this holds before any insertion result exists.
    /// A protected take's ref is issued from its take id and a counter, never from its words.
    /// </summary>
    SurfaceText ToText(Transcript t, bool live = false)
    {
        string field = t.TransformedText is { Length: > 0 } ? "transformed" : "raw";
        string text = t.BestText;
        bool isProtected = t.IsProtected();
        return new(isProtected ? protectedRefs.Issue(t.Id, field, text) : TextRef.For(t.Id, field, text), text, live, Protected: isProtected);
    }

    public SurfaceText? Active()
    {
        Transcript? t; lock (gate) t = Shown();
        // Live means "this exact take is being rewritten right now": its id is the one the coordinator is processing while it is in
        // Transforming. A stale head of the cached list (the previous take, while the new one is still being transcribed) or a take the
        // owner pinned is never live, whatever the global state is.
        bool live = t is not null && dictation.State is DictationState.Transforming && dictation.CurrentTakeId == t.TakeId;
        return t is null ? null : ToText(t, live);
    }

    /// <summary>The take the surface is looking at: the one it picked (transcript.select), otherwise the newest. Call under <see cref="gate"/>.</summary>
    Transcript? Shown() => (pinned is { } p ? takes.FirstOrDefault(x => x.Id == p) : null) ?? (takes.Count > 0 ? takes[0] : null);

    public SurfaceText? Find(Guid transcriptId, string field)
    {
        Transcript? t; lock (gate) t = takes.FirstOrDefault(x => x.Id == transcriptId);
        if (t is null) return null;
        var s = ToText(t);
        return s.Ref.Field == field ? s : null;
    }

    public async Task<InsertionResult> CopyAsync(string text, CancellationToken ct) => await insertion.CopyAsync(text, ct);

    public async Task<InsertionResult> InsertAsync(string text, Guid transcriptId, CancellationToken ct)
    {
        var tr = await store.GetAsync(transcriptId, ct);
        // A take dictated into a protected field is never typed anywhere else either (selection.insert refuses it too; this route must agree).
        if (tr is not null && tr.IsProtected())
            return new(InsertionOutcome.Refused, ReasonCode.TargetProtectedField, InsertionStrategy.None, Message: TargetEvaluator.Explain(ReasonCode.TargetProtectedField));
        var target = await targets.CaptureAsync(ct);
        var check = TargetEvaluator.Evaluate(target, target);
        if (check != ReasonCode.None && !TargetEvaluator.IsDegradable(check))
            return new(InsertionOutcome.Held, check, InsertionStrategy.None, Message: TargetEvaluator.Explain(check));
        var result = await insertion.InsertAsync(new InsertionRequest(target, text, settings.Current.ClipboardPolicy, tr?.TakeId ?? Guid.Empty), ct);
        if (tr is not null)
        {
            // The session view reports the last insertion, so an insertion made from the surface must be recorded like any other.
            try { await store.SaveAsync(tr with { LastInsertion = new(result.Outcome, result.Reason, result.Strategy, clock.UtcNow) }, ct); await ReloadAsync(); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { /* the insertion happened; a failed bookkeeping write is not reported to the surface as an insertion failure */ }
        }
        return result;
    }

    public JsonObject? ViewSnapshot(string view)
    {
        switch (view)
        {
            case "session":
            {
                Transcript? t; lock (gate) t = Shown();
                var current = ModeCatalog.Canonical(settings.Current.Mode);
                return new JsonObject
                {
                    ["state"] = StateName(dictation.State), ["mode"] = (int)current, ["modeLabel"] = ModeCatalog.Visible.FirstOrDefault(m => m.Mode == current)?.Name ?? current.ToString(),
                    ["armedMode"] = null, ["activeTranscriptId"] = t?.Id.ToString(), ["activeProtected"] = t?.IsProtected() ?? false,
                    // A protected take's destination label is withheld: Logi gets masked metadata only (contract section 9).
                    ["target"] = t is null || t.IsProtected() ? "" : t.TargetApp,
                    ["provider"] = (t?.Provider ?? ProviderId.None).ToString(),
                    ["clipboardPolicy"] = settings.Current.ClipboardPolicy.ToString(),
                    ["lastInsertion"] = t?.LastInsertion?.Outcome.ToString() ?? "NotAttempted",
                    ["failureReason"] = lastFailure == ReasonCode.None ? null : lastFailure.ToString(),
                    ["privacyBlank"] = PrivacyBlank
                };
            }
            case "modes":
                return new JsonObject
                {
                    ["modes"] = new JsonArray(dictation.ListModes().Select(m => (JsonNode)new JsonObject
                    {
                        ["id"] = (int)m.Mode, ["label"] = m.Name, ["tier"] = m.Tier == ModeTier.Core ? "core" : "oneshot", ["slot"] = m.Slot, ["current"] = m.IsCurrent
                    }).ToArray())
                };
            case "takes":
            {
                IReadOnlyList<Transcript> list; lock (gate) list = takes;
                return new JsonObject
                {
                    ["takes"] = new JsonArray(list.Select((t, i) => (JsonNode)new JsonObject
                    {
                        ["id"] = t.Id.ToString(), ["slot"] = i + 1, ["captured"] = t.Captured, ["mode"] = (int)t.Mode, ["transform"] = t.Transform.ToString(),
                        ["insertion"] = t.LastInsertion?.Outcome.ToString() ?? "NotAttempted", ["target"] = t.IsProtected() ? "" : t.TargetApp,
                        ["protected"] = t.IsProtected(),
                        ["preview"] = PrivacyBlank ? "" : t.IsProtected() ? LensSession.Mask : Preview(t.BestText)
                    }).ToArray())
                };
            }
            case "usage":
            {
                var u = meter.Snapshot(settings.Current.Caps);
                return new JsonObject
                {
                    ["audioPercent"] = Math.Round(u.AudioFraction * 100), ["textTokenPercent"] = Math.Round(u.TextTokenFraction * 100),
                    ["textRequestPercent"] = Math.Round(u.TextRequestFraction * 100), ["warn"] = u.Warn, ["atCap"] = u.AtCap
                };
            }
            default: return null;
        }
    }

    static bool TryId(JsonObject body, out Guid id)
    {
        id = Guid.Empty;
        return body["id"] is JsonValue v && v.TryGetValue<string>(out var text) && Guid.TryParse(text, out id);
    }

    /// <summary>A mode can arrive as its numeric id (what the modes view publishes), that id as text, or its name (the contract's wording).</summary>
    static DictationMode? ParseMode(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<int>(out var id)) return ModeCatalog.Visible.Any(m => (int)m.Mode == id) ? (DictationMode)id : null;
        if (!v.TryGetValue<string>(out var text) || text.Length == 0) return null;
        if (int.TryParse(text, out id)) return ModeCatalog.Visible.Any(m => (int)m.Mode == id) ? (DictationMode)id : null;
        return ModeCatalog.Visible.FirstOrDefault(m => m.Name.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } named ? named.Mode : null;
    }

    /// <summary>A whole number from a JSON number or numeric text; an absent value is 0. Anything else is false (a bad request, never an exception).</summary>
    static bool TryWholeNumber(JsonNode? n, out int value)
    {
        value = 0;
        if (n is null) return true;
        if (n is not JsonValue v) return false;
        string? literal = v.GetValueKind() switch
        {
            System.Text.Json.JsonValueKind.Number => v.ToJsonString(),
            System.Text.Json.JsonValueKind.String => v.TryGetValue<string>(out var text) ? text : null,
            _ => null
        };
        return literal is not null && int.TryParse(literal, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out value);
    }

    static string Preview(string text)
    {
        string one = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return one.Length <= PreviewChars ? one : one[..(PreviewChars - 1)] + "…";
    }

    static string StateName(DictationState s) => s switch
    {
        DictationState.Idle => "idle", DictationState.Arming => "arming", DictationState.Listening or DictationState.Segmenting => "listening",
        DictationState.Transcribing or DictationState.Transforming => "processing", DictationState.Inserting => "processing",
        DictationState.Completed => "inserted", DictationState.Failed => "failed", _ => "idle"
    };

    public async Task<JsonObject?> HandleIntentAsync(string name, JsonObject body, CancellationToken ct)
    {
        switch (name)
        {
            case "record.toggle":
            {
                if (dictation.IsActive)
                {
                    // Stopping runs the whole take (transcribe, rewrite, insert) and only returns when it is finished. The pipe answers one request
                    // at a time, so waiting here would stall pings and hold back the very state events that report progress. Start the stop,
                    // answer now; the surface follows the session view. The background task only ever stops: if the session ended between the
                    // check above and the task running, StopAsync finds none and does nothing (a toggle would start a new recording, which the
                    // surface never asked for). Hold-to-talk ends on release, so a toggle never stops it.
                    if (dictation.ActiveStyle != RecordingStyle.Hold)
                        _ = Task.Run(async () => { try { await dictation.StopAsync(); } catch (Exception) { /* the session view reports the outcome */ } });
                    return new JsonObject { ["started"] = false, ["state"] = StateName(dictation.State) };
                }
                // Start only (never toggle): if a session appeared since the check, this answers AlreadyRunning instead of stopping it.
                var r = await dictation.StartAsync(ct: ct);
                return new JsonObject { ["started"] = r.Ok, ["state"] = StateName(dictation.State) };
            }
            case "mode.list": return ViewSnapshot("modes");
            case "mode.select":
            {
                if (ParseMode(body["mode"]) is not { } picked) return new JsonObject { ["ok"] = false, ["reason"] = "bad_request" };
                dictation.SelectMode(picked); Changed?.Invoke();
                return ViewSnapshot("modes");
            }
            case "mode.step":
            {
                var ring = dictation.ListModes().Where(m => m.Tier == ModeTier.Core).ToList();
                int at = Math.Max(0, ring.FindIndex(m => m.IsCurrent));
                if (!TryWholeNumber(body["delta"], out int delta)) return new JsonObject { ["ok"] = false, ["reason"] = "bad_request" };
                // Long arithmetic: a huge delta (int.MaxValue is accepted) must clamp to the last mode, never wrap past it to the first.
                if (ring.Count > 0) dictation.SelectMode(ring[(int)Math.Clamp((long)at + delta, 0L, ring.Count - 1L)].Mode);
                Changed?.Invoke();
                return ViewSnapshot("modes");
            }
            case "transcript.recent.list": return ViewSnapshot("takes");
            case "transcript.select":
            {
                if (!TryId(body, out var id)) return new JsonObject { ["ok"] = false, ["reason"] = "bad_request" };
                bool known; lock (gate) known = takes.Any(x => x.Id == id);
                if (!known) return new JsonObject { ["ok"] = false, ["reason"] = "not_found" };
                pinned = id; Changed?.Invoke();
                return new JsonObject { ["transcriptId"] = id.ToString() };
            }
            case "transcript.transform":
            {
                if (transcripts is null) return null;
                if (!TryId(body, out var id)) return new JsonObject { ["ok"] = false, ["reason"] = "bad_request" };
                var mode = ParseMode(body["mode"]);
                // A take dictated into a protected field is never sent to a rewrite provider again.
                // Both the stored take and the copy the surface is looking at are asked, so a take that gained the flag between the two is still refused.
                bool shownProtected; lock (gate) shownProtected = takes.Any(x => x.Id == id && x.IsProtected());
                if (shownProtected || await store.GetAsync(id, ct) is { } source && source.IsProtected()) return new JsonObject { ["ok"] = false, ["reason"] = "protected_target" };
                var done = await transcripts.RetransformAsync(id, mode, ct);
                if (!done.Ok) return new JsonObject { ["ok"] = false, ["reason"] = done.Reason == ReasonCode.TranscriptNotFound ? "not_found" : "unavailable" };
                await ReloadAsync();
                return new JsonObject { ["transcriptId"] = id.ToString() };
            }
            case "transcript.copy" or "transcript.insert":
            {
                if (!TryId(body, out var id)) return new JsonObject { ["ok"] = false, ["reason"] = "bad_request" };
                var t = await store.GetAsync(id, ct);
                if (t is null) return new JsonObject { ["ok"] = false, ["reason"] = "not_found" };
                var r = name == "transcript.copy" ? await CopyAsync(t.BestText, ct) : await InsertAsync(t.BestText, id, ct);
                bool landed = r.Outcome is InsertionOutcome.Confirmed or InsertionOutcome.CopiedOnly or InsertionOutcome.Unconfirmed;
                var res = new JsonObject { ["outcome"] = r.Outcome.ToString(), ["reason"] = r.Reason.ToString() };
                if (!landed) { res["ok"] = false; res["reason"] = r.Reason == ReasonCode.TargetProtectedField ? "protected_target" : "unavailable"; res["outcome"] = r.Outcome.ToString(); }
                return res;
            }
            case "app.open":
                // This build only brings Command Center to the front; `view` is accepted for forward compatibility and not acted on yet (contract 7.1).
                openApp(body["view"] is JsonValue ov && ov.TryGetValue<string>(out var view) ? view : null);
                return new JsonObject();
            case "logs.open": openLogs(); return new JsonObject();
            default: return null;
        }
    }
}
