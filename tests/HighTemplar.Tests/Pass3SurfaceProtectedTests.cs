using System.Text.Json.Nodes;
using HighTemplar.Application;
using HighTemplar.Engine;
using Xunit;

namespace HighTemplar.Tests;

/// <summary>
/// Pass 3 surface decisions: a protected take reaches a control surface as masked metadata only and nothing a surface (or a provider)
/// can observe depends on its words; true partial transcription is advertised as unavailable. Synthetic text only.
/// </summary>
sealed class Pass3SurfaceEditor : ISelectedChunkEditor
{
    public int Calls { get; private set; }
    public Task<ChunkEditResult> EditAsync(ChunkEditRequest r, TargetInfo destination, CancellationToken ct)
    {
        Calls++;
        return Task.FromResult(new ChunkEditResult(true, new(Guid.NewGuid(), r.Chunk, "edited", r.SpokenInstruction, ProviderId.Groq, DateTimeOffset.UnixEpoch), ReasonCode.None));
    }
}

/// <summary>The real adapter wired with the real use cases over the in-memory rig.</summary>
sealed class Pass3SurfaceRig
{
    public Rig Rig { get; } = new([]);
    public SurfaceHostAdapter Host { get; }
    public TranscriptUseCases Use { get; }
    public DictationService Service { get; }

    public Pass3SurfaceRig(params Transcript[] seed)
    {
        foreach (var t in seed) Rig.Store.Items.Add(t);
        Service = new DictationService(Rig.Coordinator, Rig.Settings, new Pass2EngineSettingsWriter(Rig.Settings));
        Use = new TranscriptUseCases(new RecentTranscripts(Rig.Store), Rig.Store, Rig.Pipeline, Rig.Insertion, Rig.Targets, Rig.Settings, Rig.Clock, Rig.Diagnostics);
        Host = new SurfaceHostAdapter(Service, new RecentTranscripts(Rig.Store), Rig.Store, Rig.Meter, Rig.Settings, Rig.Insertion, Rig.Targets, Rig.Clock, _ => { }, () => { }, Use);
    }

    public static Transcript Take(string raw, string shape = "sticky", int minute = 1) => new()
    {
        Id = Guid.NewGuid(), TakeId = Guid.NewGuid(), Captured = new DateTimeOffset(2026, 12, 5, 12, minute, 0, TimeSpan.Zero), RawText = raw,
        Mode = DictationMode.Clean, Provider = ProviderId.Groq, TargetApp = "synthetic-app",
        ProtectedDestination = shape == "sticky",
        // "legacy": stored before the sticky flag existed, protected only by its recorded refusal.
        LastInsertion = shape == "legacy" ? new(InsertionOutcome.Refused, ReasonCode.TargetProtectedField, InsertionStrategy.None, DateTimeOffset.UnixEpoch) : null
    };

    public static Transcript Ordinary(string raw, int minute = 1) => Take(raw, "none", minute);

    public async Task Loaded() => await Pass2EngineHostRig.WaitUntil(() => Host.Active() is not null, "takes loaded");
}

public class Pass3SurfaceProtectedLensTests
{
    static readonly Guid Id = Guid.Parse("33333333-3333-3333-3333-333333333333");

    static SurfaceMessage Req(string name, JsonObject? body = null) => new(1, "req", "r-" + name, name, false, body ?? new JsonObject());

    static string LongText(int sentences) => string.Join(' ', Enumerable.Range(1, sentences).Select(i => $"Synthetic secret sentence number {i} is here."));

    static SurfaceText Protected(string text, Guid? id = null) => new(TextRef.For(id ?? Id, "raw", text), text, false, true);

    static async Task<SurfaceEndpoint> Ready(Pass2EngineHost host, ISelectedChunkEditor? editor = null, int rows = 3, int cols = 3)
    {
        var ep = new SurfaceEndpoint(host, editor ?? new UnavailableChunkEditor());
        var hello = await ep.HandleAsync(Req("hello", new()
        {
            ["contract"] = new JsonObject { ["major"] = 1 }, ["surface"] = new JsonObject { ["rows"] = rows, ["cols"] = cols, ["maxCharsPerTile"] = 20, ["maxLines"] = 3 }
        }), default);
        Assert.True(hello.Body!["ok"]!.GetValue<bool>());
        return ep;
    }

    static async Task<JsonObject> Lens(SurfaceEndpoint ep) => (await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "lens" }), default)).Body!.AsObject();

    static string Code(SurfaceMessage m) => m.Body!["code"]!.GetValue<string>();

    // ---- decision 1: no in-speech text ----

    [Fact]
    public async Task Hello_advertises_true_partial_transcription_as_unavailable()
    {
        var ep = new SurfaceEndpoint(new Pass2EngineHost(), new UnavailableChunkEditor());
        var hello = await ep.HandleAsync(Req("hello", new() { ["contract"] = new JsonObject { ["major"] = 1 } }), default);
        var caps = hello.Body!["capabilities"]!.AsObject();
        Assert.True(caps.ContainsKey("transcript.partial"));
        Assert.False(caps["transcript.partial"]!.GetValue<bool>());
        Assert.True(caps["lens.grid"]!.GetValue<bool>()); // the capabilities that are real stay real
    }

    [Fact]
    public async Task No_view_claims_partial_or_streaming_text_and_no_text_exists_while_the_owner_is_speaking()
    {
        var earlier = Pass3SurfaceRig.Ordinary("An earlier finished take.");
        var rig = new Pass3SurfaceRig(earlier);
        await rig.Loaded();
        var ep = new SurfaceEndpoint(rig.Host, new UnavailableChunkEditor());
        await ep.HandleAsync(Req("hello", new() { ["contract"] = new JsonObject { ["major"] = 1 } }), default);

        var machine = rig.Rig.Coordinator.Machine;
        machine.Transition(DictationState.Arming);
        machine.Transition(DictationState.Listening);

        var session = (await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "session" }), default)).Body!;
        var lens = await Lens(ep);
        // Accurate recording state, and the lens still shows the previous finished take, unflagged: nothing newer has text yet.
        Assert.Equal("listening", session["state"]!.GetValue<string>());
        Assert.False(lens["live"]!.GetValue<bool>());
        Assert.Equal(earlier.Id.ToString(), lens["textRef"]!["transcriptId"]!.GetValue<string>());
        foreach (var json in new[] { session.ToJsonString(), lens.ToJsonString() })
        {
            Assert.DoesNotContain("partial", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("interim", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("stream", json, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void The_contract_documents_the_partial_capability_and_when_it_may_be_revisited()
    {
        string doc = File.ReadAllText(ContractPath());
        Assert.Contains("\"transcript.partial\":false", doc.Replace(" ", ""));
        Assert.Contains("Parakeet", doc);
        Assert.Contains("Silero", doc);
        Assert.Contains("freeze", doc);
    }

    internal static string ContractPath()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            string p = Path.Combine(d.FullName, "docs", "contracts", "logi-surface-v1.md");
            if (File.Exists(p)) return p;
        }
        throw new FileNotFoundException("docs/contracts/logi-surface-v1.md not found above the test binaries.");
    }

    // ---- decision 2: the lens of a protected take carries nothing derived from the text ----

    [Theory]
    [InlineData(1, 3, 3)]
    [InlineData(2, 3, 3)]
    [InlineData(40, 3, 3)]
    [InlineData(400, 3, 3)]
    [InlineData(400, 2, 2)]
    public async Task A_protected_lens_is_one_masked_cell_on_one_page_whatever_the_length(int sentences, int rows, int cols)
    {
        string text = LongText(sentences);
        var ep = await Ready(new Pass2EngineHost { ActiveFn = () => Protected(text) }, rows: rows, cols: cols);
        var body = await Lens(ep);
        string json = body.ToJsonString();

        Assert.Equal(1, body["chunkCount"]!.GetValue<int>());
        Assert.Equal(1, body["pageCount"]!.GetValue<int>());
        Assert.Equal(0, body["pageIndex"]!.GetValue<int>());
        Assert.False(body["hasNext"]!.GetValue<bool>());
        Assert.False(body["hasPrevious"]!.GetValue<bool>());
        Assert.True(body["protected"]!.GetValue<bool>());
        var cells = body["cells"]!.AsArray();
        Assert.Equal(rows * cols, cells.Count);
        var filled = cells.Where(c => c!["text"]!.GetValue<string>().Length > 0).ToList();
        Assert.Equal("•••", Assert.Single(filled)!["text"]!.GetValue<string>());
        Assert.False(filled[0]!["truncated"]!.GetValue<bool>());
        Assert.False(filled[0]!["continuesToNext"]!.GetValue<bool>());
        Assert.DoesNotContain("secret", json);
        Assert.DoesNotContain("sentence", json);

        var selection = (await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "selection" }), default)).Body!;
        Assert.Equal(1, selection["chunkCount"]!.GetValue<int>());
    }

    [Fact]
    public async Task Two_protected_takes_of_very_different_lengths_publish_byte_identical_lenses()
    {
        // Same take id, fresh connections: only the text differs. Ids and versions come from the take id and a counter, so even those match.
        var shortEp = await Ready(new Pass2EngineHost { ActiveFn = () => Protected("a") });
        var longEp = await Ready(new Pass2EngineHost { ActiveFn = () => Protected(LongText(300)) });
        Assert.Equal((await Lens(shortEp)).ToJsonString(), (await Lens(longEp)).ToJsonString());
        Assert.Equal(await Sel(shortEp), await Sel(longEp));
    }

    static async Task<string> Sel(SurfaceEndpoint ep) => (await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "selection" }), default)).Body!.ToJsonString();

    [Fact]
    public async Task The_version_and_chunk_id_of_a_protected_text_are_not_derived_from_the_words()
    {
        string a = "hunter2 is the password", b = "a completely different secret";
        var first = await Lens(await Ready(new Pass2EngineHost { ActiveFn = () => Protected(a) }));
        var second = await Lens(await Ready(new Pass2EngineHost { ActiveFn = () => Protected(b) }));
        string v1 = first["textRef"]!["version"]!.GetValue<string>(), v2 = second["textRef"]!["version"]!.GetValue<string>();
        Assert.Equal(v1, v2); // first issue for this take id, whatever the words
        Assert.Equal(first["cells"]![0]!["chunkId"]!.GetValue<string>(), second["cells"]![0]!["chunkId"]!.GetValue<string>());
        Assert.NotEqual(TextRef.VersionOf(a), v1);
        Assert.DoesNotContain(TextRef.VersionOf(a), first.ToJsonString());
        Assert.DoesNotContain(TextRef.VersionOf(b), second.ToJsonString());
    }

    [Fact]
    public async Task A_changed_protected_text_gets_a_new_counter_version_so_stale_selections_are_still_caught()
    {
        string text = "synthetic one";
        var host = new Pass2EngineHost { ActiveFn = () => Protected(text) };
        var ep = await Ready(host);
        var before = await Lens(ep);
        var oldRef = before["textRef"]!.DeepClone().AsObject();
        string oldChunk = before["cells"]![0]!["chunkId"]!.GetValue<string>();
        while (ep.Pending.TryDequeue(out _)) { }

        text = "synthetic two, which is different";
        Assert.True(ep.Refresh());
        var after = await Lens(ep);
        Assert.NotEqual(oldRef["version"]!.GetValue<string>(), after["textRef"]!["version"]!.GetValue<string>());

        var stale = await ep.HandleAsync(Req("selection.set", new() { ["chunkId"] = oldChunk, ["textRef"] = oldRef }), default);
        Assert.Equal("stale_selection", Code(stale));
        // The same text asked again keeps its token: nothing is republished for nothing.
        Assert.False(ep.Refresh());
    }

    [Fact]
    public async Task A_take_that_gains_the_protected_mark_collapses_to_one_masked_page_and_republishes_selection()
    {
        bool prot = false;
        string text = LongText(60);
        var host = new Pass2EngineHost { ActiveFn = () => new(TextRef.For(Id, "raw", text), text, false, prot) };
        var ep = await Ready(host);
        var open = await Lens(ep);
        Assert.True(open["pageCount"]!.GetValue<int>() > 1);
        await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "selection" }), default);
        while (ep.Pending.TryDequeue(out _)) { }

        prot = true;
        Assert.True(ep.Refresh());
        var events = new List<SurfaceMessage>();
        while (ep.Pending.TryDequeue(out var e)) events.Add(e);
        var lens = events.Single(e => e.Name == "view.changed" && e.Body!["view"]!.GetValue<string>() == "lens").Body!["body"]!;
        Assert.Equal(1, lens["pageCount"]!.GetValue<int>());
        Assert.Equal(1, lens["chunkCount"]!.GetValue<int>());
        Assert.True(lens["protected"]!.GetValue<bool>());
        Assert.DoesNotContain("secret", lens.ToJsonString());
        var selection = events.Single(e => e.Name == "selection.changed").Body!;
        Assert.Equal(1, selection["chunkCount"]!.GetValue<int>());
        Assert.Equal(lens["cells"]![0]!["chunkId"]!.GetValue<string>(), selection["anchorChunkId"]!.GetValue<string>());
    }

    [Fact]
    public async Task Paging_and_stepping_a_protected_lens_stay_on_the_one_masked_chunk()
    {
        var ep = await Ready(new Pass2EngineHost { ActiveFn = () => Protected(LongText(100)) });
        var lens = await Lens(ep);
        string chunk = lens["cells"]![0]!["chunkId"]!.GetValue<string>();
        var paged = await ep.HandleAsync(Req("lens.page", new() { ["delta"] = 5 }), default);
        Assert.True(paged.Body!["ok"]!.GetValue<bool>());
        Assert.Equal(chunk, paged.Body["activeChunkId"]!.GetValue<string>());
        var stepped = await ep.HandleAsync(Req("selection.step", new() { ["delta"] = 50 }), default);
        Assert.Equal(chunk, stepped.Body!["activeChunkId"]!.GetValue<string>());
        Assert.Equal(0, stepped.Body["endIndex"]!.GetValue<int>());
    }

    [Fact]
    public async Task An_ordinary_lens_is_unchanged_and_reports_protected_false()
    {
        string text = LongText(30);
        var ep = await Ready(new Pass2EngineHost { ActiveFn = () => new(TextRef.For(Id, "raw", text), text, false, false) });
        var body = await Lens(ep);
        Assert.False(body["protected"]!.GetValue<bool>());
        Assert.True(body["chunkCount"]!.GetValue<int>() > 9);
        Assert.Equal(TextRef.VersionOf(text), body["textRef"]!["version"]!.GetValue<string>());
        Assert.Contains("Synthetic secret", body.ToJsonString());
    }

    // ---- decision 2: refusals on a protected lens ----

    [Fact]
    public async Task Transform_and_insert_on_a_protected_lens_are_refused_and_never_reach_the_editor_or_the_host()
    {
        var host = new Pass2EngineHost { ActiveFn = () => Protected("synthetic protected words") };
        var editor = new Pass3SurfaceEditor();
        var ep = await Ready(host, editor);
        await Lens(ep);

        Assert.Equal("protected_target", Code(await ep.HandleAsync(Req("selection.transform", new() { ["mode"] = "Tight" }), default)));
        Assert.Equal("protected_target", Code(await ep.HandleAsync(Req("selection.transform", new() { ["instruction"] = "make it shorter" }), default)));
        Assert.Equal("protected_target", Code(await ep.HandleAsync(Req("selection.insert"), default)));
        Assert.Equal(0, editor.Calls);
        Assert.Empty(host.Inserted);
    }

    [Fact]
    public async Task A_surface_refusal_also_holds_when_only_the_hosts_active_take_is_protected()
    {
        // The lens was loaded unprotected, the host's current take has since become protected and the refresh has not run yet: still refused.
        bool prot = false;
        var host = new Pass2EngineHost { ActiveFn = () => new(TextRef.For(Id, "raw", "synthetic words"), "synthetic words", false, prot) };
        var editor = new Pass3SurfaceEditor();
        var ep = await Ready(host, editor);
        await Lens(ep);
        prot = true;
        Assert.Equal("protected_target", Code(await ep.HandleAsync(Req("selection.transform", new() { ["mode"] = "Tight" }), default)));
        Assert.Equal("protected_target", Code(await ep.HandleAsync(Req("selection.insert"), default)));
        Assert.Equal(0, editor.Calls);
        Assert.Empty(host.Inserted);
    }

    [Fact]
    public async Task Copy_of_a_protected_take_copies_the_whole_take_on_this_pc_and_the_responses_carry_no_text()
    {
        string text = "synthetic protected words. " + LongText(20);
        var host = new Pass2EngineHost { ActiveFn = () => Protected(text) };
        var ep = await Ready(host);
        await Lens(ep);
        while (ep.Pending.TryDequeue(out _)) { }

        var copy = await ep.HandleAsync(Req("selection.copy"), default);

        Assert.True(copy.Body!["ok"]!.GetValue<bool>());
        Assert.False(copy.Sensitive);
        Assert.DoesNotContain("synthetic", copy.ToLine());
        Assert.DoesNotContain("synthetic", string.Concat(ep.Pending.Select(e => e.ToLine())));
        Assert.Empty(host.Inserted);
    }

    // ---- decision 2: the real host adapter ----

    public static TheoryData<string> Shapes => new() { "sticky", "legacy" };

    [Theory]
    [MemberData(nameof(Shapes))]
    public async Task The_takes_and_session_views_carry_masked_metadata_only_for_a_protected_take(string shape)
    {
        var secret = Pass3SurfaceRig.Take("synthetic hunter2 password text that is rather long indeed", shape, minute: 2);
        var other = Pass3SurfaceRig.Ordinary("An ordinary earlier take that is visible.", minute: 1);
        var rig = new Pass3SurfaceRig(secret, other);
        await rig.Loaded();

        var takes = rig.Host.ViewSnapshot("takes")!["takes"]!.AsArray();
        var masked = takes.Single(t => t!["id"]!.GetValue<string>() == secret.Id.ToString())!;
        Assert.Equal("•••", masked["preview"]!.GetValue<string>());
        Assert.True(masked["protected"]!.GetValue<bool>());
        Assert.Equal("", masked["target"]!.GetValue<string>());
        var ordinary = takes.Single(t => t!["id"]!.GetValue<string>() == other.Id.ToString())!;
        Assert.False(ordinary["protected"]!.GetValue<bool>());
        Assert.Equal("synthetic-app", ordinary["target"]!.GetValue<string>());
        Assert.Contains("ordinary earlier", ordinary["preview"]!.GetValue<string>());

        var session = rig.Host.ViewSnapshot("session")!;
        Assert.Equal(secret.Id.ToString(), session["activeTranscriptId"]!.GetValue<string>());
        Assert.True(session["activeProtected"]!.GetValue<bool>());
        Assert.Equal("", session["target"]!.GetValue<string>());
        foreach (string json in new[] { masked.ToJsonString(), session.ToJsonString() })
        {
            Assert.DoesNotContain("hunter2", json);
            Assert.DoesNotContain("password", json);
        }
    }

    [Fact]
    public async Task Previews_of_protected_takes_have_constant_length_whatever_the_words()
    {
        var a = Pass3SurfaceRig.Take("x", minute: 1);
        var b = Pass3SurfaceRig.Take(LongText(200), minute: 2);
        var rig = new Pass3SurfaceRig(a, b);
        await rig.Loaded();
        var previews = rig.Host.ViewSnapshot("takes")!["takes"]!.AsArray().Select(t => t!["preview"]!.GetValue<string>()).ToList();
        Assert.Equal(2, previews.Count);
        Assert.All(previews, p => Assert.Equal("•••", p));
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public async Task The_adapter_lens_of_a_protected_take_is_masked_from_the_first_event_with_ids_not_derived_from_the_words(string shape)
    {
        var secret = Pass3SurfaceRig.Take(LongText(80), shape);
        var rig = new Pass3SurfaceRig(secret);
        await rig.Loaded();
        var active = rig.Host.Active()!;
        Assert.True(active.Protected);
        Assert.NotEqual(TextRef.VersionOf(active.Text), active.Ref.Version); // the host's own ref is not a hash of the words either

        var ep = new SurfaceEndpoint(rig.Host, new UnavailableChunkEditor());
        await ep.HandleAsync(Req("hello", new() { ["contract"] = new JsonObject { ["major"] = 1 } }), default);
        var lens = await Lens(ep);
        Assert.Equal(1, lens["pageCount"]!.GetValue<int>());
        Assert.Equal(1, lens["chunkCount"]!.GetValue<int>());
        Assert.True(lens["protected"]!.GetValue<bool>());
        Assert.DoesNotContain("secret", lens.ToJsonString());
        Assert.NotEqual(TextRef.VersionOf(active.Text), lens["textRef"]!["version"]!.GetValue<string>());
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public async Task Transcript_transform_and_insert_refuse_a_protected_take_and_never_reach_a_provider_or_another_window(string shape)
    {
        var secret = Pass3SurfaceRig.Take("synthetic protected words", shape);
        var rig = new Pass3SurfaceRig(secret);
        await rig.Loaded();
        var ep = new SurfaceEndpoint(rig.Host, new UnavailableChunkEditor());
        var hello = await ep.HandleAsync(Req("hello", new() { ["contract"] = new JsonObject { ["major"] = 1 } }), default);
        Assert.Contains(hello.Body!["intents"]!.AsArray(), n => n!.GetValue<string>() == "transcript.transform");
        var before = rig.Rig.Store.Items.Single();

        var transform = await ep.HandleAsync(Req("transcript.transform", new() { ["id"] = secret.Id.ToString(), ["mode"] = "Formal" }), default);
        var insert = await ep.HandleAsync(Req("transcript.insert", new() { ["id"] = secret.Id.ToString() }), default);

        Assert.Equal("protected_target", Code(transform));
        Assert.Equal("protected_target", Code(insert));
        Assert.Equal(0, rig.Rig.Transform.Calls);
        Assert.Empty(rig.Rig.Insertion.Inserted);
        Assert.Equal(before, rig.Rig.Store.Items.Single()); // nothing recorded over the take either
        Assert.DoesNotContain("synthetic", transform.ToLine() + insert.ToLine());
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public async Task Transcript_copy_stays_local_and_the_response_carries_no_text(string shape)
    {
        var secret = Pass3SurfaceRig.Take("synthetic protected words", shape);
        var rig = new Pass3SurfaceRig(secret);
        await rig.Loaded();
        var ep = new SurfaceEndpoint(rig.Host, new UnavailableChunkEditor());
        await ep.HandleAsync(Req("hello", new() { ["contract"] = new JsonObject { ["major"] = 1 } }), default);

        var copy = await ep.HandleAsync(Req("transcript.copy", new() { ["id"] = secret.Id.ToString() }), default);

        Assert.True(copy.Body!["ok"]!.GetValue<bool>());
        Assert.DoesNotContain("synthetic", copy.ToLine());
        Assert.Equal(["synthetic protected words"], rig.Rig.Insertion.Copied);
        Assert.Empty(rig.Rig.Insertion.Inserted);
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public async Task The_use_cases_and_the_adapter_share_one_predicate_for_retransform_and_insert(string shape)
    {
        var secret = Pass3SurfaceRig.Take("synthetic protected words", shape);
        var rig = new Pass3SurfaceRig(secret);
        await rig.Loaded();
        rig.Rig.Targets.Captured = new TargetInfo { WindowHandle = 5, ProcessId = 5, AppLabel = "Notepad", Class = TargetClass.PlainEditor };

        var retransform = await rig.Use.RetransformAsync(secret.Id, DictationMode.Formal);
        var insert = await rig.Use.InsertAsync(secret.Id);
        var viaAdapter = await rig.Host.InsertAsync(secret.RawText, secret.Id, default);

        Assert.Equal(ReasonCode.TargetProtectedField, retransform.Reason);
        Assert.Equal(ReasonCode.TargetProtectedField, insert.Reason);
        Assert.Equal(ReasonCode.TargetProtectedField, viaAdapter.Reason);
        Assert.Equal(0, rig.Rig.Transform.Calls);
        Assert.Empty(rig.Rig.Insertion.Inserted);
        Assert.True((await rig.Use.CopyAsync(secret.Id)).Ok); // explicit local copy stays
    }

    [Fact]
    public async Task An_ordinary_take_still_transforms_and_inserts_from_the_surface()
    {
        var plain = Pass3SurfaceRig.Ordinary("synthetic ordinary words");
        var rig = new Pass3SurfaceRig(plain);
        await rig.Loaded();
        var ep = new SurfaceEndpoint(rig.Host, new UnavailableChunkEditor());
        await ep.HandleAsync(Req("hello", new() { ["contract"] = new JsonObject { ["major"] = 1 } }), default);

        var insert = await ep.HandleAsync(Req("transcript.insert", new() { ["id"] = plain.Id.ToString() }), default);

        Assert.True(insert.Body!["ok"]!.GetValue<bool>());
        Assert.Single(rig.Rig.Insertion.Inserted);
    }
}
