using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using HighTemplar.Engine;

namespace HighTemplar.Tests;

public class StormChunkerTests
{
    const string Sample = "So the dial moves one chunk at a time. Then the keypad shows the next nine cells, and I can pick one! " +
        "Open C:\\Synthetic\\Folder\\Sub\\file-with-a-very-long-name.txt next, then version 3.5 is fine? Last bit";

    static readonly SurfaceMetrics M = new(3, 3, 34, 3);

    [Fact]
    public void Chunks_cover_the_text_in_order_without_gaps_or_overlap()
    {
        var chunks = StormChunker.Chunk(Sample, "v1", M);
        Assert.True(chunks.Count > 4);
        int pos = chunks[0].Start;
        Assert.True(string.IsNullOrWhiteSpace(Sample[..pos]));
        foreach (var c in chunks) { Assert.Equal(pos, c.Start); pos = c.Start + c.Length; }
        Assert.True(string.IsNullOrWhiteSpace(Sample[pos..]));
        Assert.Equal(Enumerable.Range(0, chunks.Count), chunks.Select(c => c.Index));
    }

    [Fact]
    public void Same_text_and_metrics_give_the_same_chunks_and_ids_differ_across_versions()
    {
        var a = StormChunker.Chunk(Sample, "v1", M); var b = StormChunker.Chunk(Sample, "v1", M); var c = StormChunker.Chunk(Sample, "v2", M);
        Assert.Equal(a.Select(x => x.Id), b.Select(x => x.Id));
        Assert.Empty(a.Select(x => x.Id).Intersect(c.Select(x => x.Id)));
        Assert.Equal(a.Count, a.Select(x => x.Id).Distinct().Count());
    }

    [Fact]
    public void Display_text_fits_the_tile_and_a_long_literal_is_kept_whole_and_truncated()
    {
        var chunks = StormChunker.Chunk(Sample, "v1", M);
        Assert.All(chunks, c => Assert.True(c.Text.Length <= 34));
        var lit = chunks.Single(c => c.Truncated);
        Assert.Contains("C:\\Synthetic", lit.Text);
        Assert.EndsWith("…", lit.Text);
        Assert.Contains("file-with-a-very-long-name.txt", Sample[lit.Start..(lit.Start + lit.Length)]);
    }

    [Fact]
    public void A_decimal_point_is_not_a_sentence_end_and_cut_sentences_are_flagged_as_continuing()
    {
        var chunks = StormChunker.Chunk("Use version 3.5 now and then go home early please.", "v", new(1, 1, 20, 1));
        Assert.DoesNotContain(chunks, c => c.Text.EndsWith("3."));
        var cut = chunks.Where(c => c.ContinuesToNext).ToList();
        Assert.NotEmpty(cut);
        Assert.All(cut, c => Assert.True(chunks[c.Index + 1].ContinuesFromPrevious));
    }

    [Fact]
    public void Empty_and_whitespace_text_has_no_chunks() => Assert.Empty(StormChunker.Chunk("  \n ", "v", M));

    [Fact]
    public void Unicode_text_is_not_split_inside_a_surrogate_pair_of_a_word()
    {
        string t = string.Concat(Enumerable.Repeat("héllo wörld 😀 ", 12));
        var chunks = StormChunker.Chunk(t, "v", new(3, 3, 24, 2));
        Assert.All(chunks, c => Assert.False(char.IsLowSurrogate(t[c.Start])));
    }
}

public class LensSessionTests
{
    static readonly string Text = string.Join(' ', Enumerable.Range(1, 40).Select(i => $"Sentence number {i} goes here."));
    static LensSession Make(bool range = true, int rows = 2, int cols = 2)
    {
        var l = new LensSession(new(rows, cols, 34, 3), range);
        l.Load(TextRef.For(Guid.Empty, "raw", Text), Text, false);
        return l;
    }

    [Fact]
    public void Pages_are_filled_row_major_and_empty_cells_pad_the_last_page()
    {
        var l = Make();
        var p = l.Page(false, false);
        Assert.Equal(4, p.Cells.Count);
        Assert.Equal(["selected", "chunk", "chunk", "chunk"], p.Cells.Select(c => c.Role));
        Assert.Equal((0, 1), (p.Cells[1].R, p.Cells[1].C));
        l.PageBy(999);
        Assert.False(l.Page(false, false).HasNext);
        Assert.Equal(l.PageCount - 1, l.Page(false, false).PageIndex);
        l.PageBy(-999);
        Assert.False(l.Page(false, false).HasPrevious);
    }

    [Fact]
    public void Step_moves_one_chunk_crosses_pages_and_clamps()
    {
        var l = Make();
        for (int i = 0; i < 5; i++) l.Step(1);
        Assert.Equal(5, l.Selection!.StartIndex);
        Assert.Equal(1, l.Page(false, false).PageIndex);
        l.Step(-100);
        Assert.Equal(0, l.Selection!.StartIndex);
        l.Step(10_000);
        Assert.Equal(l.ChunkCount - 1, l.Selection!.EndIndex);
    }

    [Fact]
    public void Range_extends_from_the_anchor_and_collapse_returns_to_the_active_end()
    {
        var l = Make();
        var first = l.Selection!.ActiveChunkId;
        l.ExtendBy(2);
        var sel = l.Selection!;
        Assert.Equal((0, 2), (sel.StartIndex, sel.EndIndex));
        Assert.Equal(first, sel.AnchorChunkId);
        var roles = l.Page(false, false).Cells.Select(c => c.Role).ToList();
        Assert.Equal(["rangeStart", "inRange", "rangeEnd", "chunk"], roles);
        Assert.Contains("Sentence number 3", l.SelectedText());
        l.Collapse();
        Assert.Equal(2, l.Selection!.StartIndex);
        Assert.Equal(2, l.Selection!.EndIndex);
    }

    [Fact]
    public void Range_is_unsupported_when_the_capability_is_off()
    {
        var l = Make(range: false);
        Assert.Equal(ReasonCode.UnsupportedIntent, l.ExtendBy(1));
        Assert.Equal(ReasonCode.UnsupportedIntent, l.Collapse());
    }

    [Fact]
    public void Stale_ref_and_unknown_chunk_are_rejected_and_do_not_move_the_selection()
    {
        var l = Make();
        l.Step(3);
        Assert.Equal(ReasonCode.StaleSelection, l.Set("nope"));
        Assert.Equal(ReasonCode.StaleSelection, l.Set(l.Selection!.ActiveChunkId, new TextRef(Guid.Empty, "raw", "old")));
        Assert.Equal(3, l.Selection!.StartIndex);
    }

    [Fact]
    public void A_new_text_version_carries_the_selection_to_the_chunk_at_the_same_offset()
    {
        var l = Make();
        l.Step(10);
        string edited = "Added intro. " + Text;
        Assert.True(l.Load(TextRef.For(Guid.Empty, "raw", edited), edited, false));
        Assert.NotNull(l.Selection);
        Assert.InRange(l.Selection!.StartIndex, 8, 12);          // nearest chunk at the same offset, not reset to 0
        Assert.Contains("Sentence number", l.SelectedText());
        Assert.False(l.Load(TextRef.For(Guid.Empty, "raw", edited), edited, false));   // same version: nothing carried
    }

    [Fact]
    public void Privacy_blank_and_protected_targets_hide_every_cell_text()
    {
        var l = Make();
        foreach (var p in new[] { l.Page(true, false), l.Page(false, true) })
            Assert.All(p.Cells.Where(c => c.Index >= 0), c => Assert.Equal("•••", c.Text));
        Assert.DoesNotContain("•••", l.Page(false, false).Cells.First().Text);
    }

    [Fact]
    public void Relayout_keeps_the_selected_position()
    {
        var l = Make();
        l.Step(7);
        string before = l.SelectedText()!;
        l.Relayout(new(3, 3, 60, 3));
        Assert.Contains(before.Split('.')[0], Text);
        Assert.NotNull(l.Selection);
        Assert.True(l.Selection!.ChunkCount < 40);
    }
}

sealed class FakeHost : ISurfaceHost
{
    public SurfaceText? Current { get; set; }
    public bool PrivacyBlank { get; set; }
    public void SetPrivacyBlank(bool on) => PrivacyBlank = on;
    public int Modes { get; set; } = 1;
    public IReadOnlyList<string> HostIntents => ["record.toggle", "mode.select"];
    public JsonObject? ViewSnapshot(string view) => view == "modes" ? new JsonObject { ["count"] = Modes } : view == "takes" ? new JsonObject { ["takes"] = new JsonArray() } : null;
    public List<string> Copied { get; } = [];
    public List<string> Inserted { get; } = [];
    public DerivedStore Derived { get; } = new();
    public SurfaceText? Active() => Current;
    public SurfaceText? Find(Guid id, string field) => Current?.Ref.TranscriptId == id && Current.Ref.Field == field ? Current : null;
    public Task<InsertionResult> CopyAsync(string t, CancellationToken ct) { Copied.Add(t); return Task.FromResult(new InsertionResult(InsertionOutcome.CopiedOnly, ReasonCode.CopiedOnly, InsertionStrategy.CopyOnly)); }
    public Task<InsertionResult> InsertAsync(string t, Guid id, CancellationToken ct) { Inserted.Add(t); return Task.FromResult(new InsertionResult(InsertionOutcome.Confirmed, ReasonCode.None, InsertionStrategy.ClipboardPaste)); }
    public Task<JsonObject?> HandleIntentAsync(string name, JsonObject body, CancellationToken ct) =>
        Task.FromResult<JsonObject?>(name == "record.toggle" ? new JsonObject { ["state"] = "listening" } : null);

    public static SurfaceText Text(string text, bool prot = false, Guid? id = null) =>
        new(TextRef.For(id ?? Guid.Parse("11111111-1111-1111-1111-111111111111"), "raw", text), text, false, prot);
}

public class SurfaceEndpointTests
{
    [Fact]
    public async Task Non_lens_views_return_a_snapshot_and_publish_view_changed_when_the_host_changes()
    {
        var (ep, host) = await Ready();
        var modes = await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "modes" }, "m1"), default);
        Assert.Equal(1, modes.Body!["count"]!.GetValue<int>());
        Assert.False(modes.Sensitive);
        var takes = await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "takes" }, "m2"), default);
        Assert.True(takes.Sensitive);
        var service = await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "service" }, "m3"), default);
        Assert.True(service.Body!["available"]!.GetValue<bool>());

        ep.Pending.Clear();
        host.Modes = 2;
        ep.Refresh();
        var evt = Assert.Single(ep.Pending, m => m.Name == "view.changed" && m.Body!["view"]!.GetValue<string>() == "modes");
        Assert.Equal(2, evt.Body!["body"]!["count"]!.GetValue<int>());
        ep.Pending.Clear();
        ep.Refresh();
        Assert.DoesNotContain(ep.Pending, m => m.Body?["view"]?.GetValue<string>() == "modes");
    }

    [Fact]
    public async Task Hello_advertises_host_intents_too()
    {
        var (ep, _) = await Ready();
        var res = await ep.HandleAsync(Req("hello", Hello()), default);
        var intents = res.Body!["intents"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        Assert.Contains("record.toggle", intents);
        Assert.Contains("selection.transform", intents);
        Assert.Contains("privacy.toggle", intents);
    }

    [Fact]
    public async Task Privacy_toggle_flips_the_host_setting_and_blanks_the_lens()
    {
        var (ep, host) = await Ready();
        await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "lens" }, "l1"), default);
        var on = await ep.HandleAsync(Req("privacy.toggle", null, "p1"), default);
        Assert.True(on.Body!["privacyBlank"]!.GetValue<bool>());
        Assert.True(host.PrivacyBlank);
        var off = await ep.HandleAsync(Req("privacy.set", new() { ["on"] = false }, "p2"), default);
        Assert.False(off.Body!["privacyBlank"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Selection_transform_accepts_the_contract_field_mode()
    {
        var editor = new RecordingEditor();
        var (ep, _) = await Ready(editor);
        await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "lens" }, "l1"), default);
        await ep.HandleAsync(Req("selection.step", new() { ["delta"] = 1 }, "s1"), default);
        await ep.HandleAsync(Req("selection.transform", new() { ["mode"] = "Tight" }, "t1"), default);
        Assert.Equal("Tight", editor.Instruction);
    }

    [Fact]
    public async Task Toast_failure_and_stopping_events_are_emitted_only_after_hello()
    {
        var host = new FakeHost { Current = FakeHost.Text(Body) };
        var ep = new SurfaceEndpoint(host, new UnavailableChunkEditor());
        ep.Toast("early"); Assert.Empty(ep.Pending);
        await ep.HandleAsync(Req("hello", Hello()), default);
        ep.Toast("No Groq key is set.", "error", 4000); ep.Failure("unavailable"); ep.Stopping();
        Assert.Equal(["toast", "failure", "service.stopping"], ep.Pending.Select(m => m.Name).ToArray());
        Assert.Equal(4000, ep.Pending.First().Body!["ttlMs"]!.GetValue<int>());
    }

    sealed class RecordingEditor : ISelectedChunkEditor
    {
        public string Instruction = "";
        public Task<ChunkEditResult> EditAsync(ChunkEditRequest r, TargetInfo target, CancellationToken ct) { Instruction = r.SpokenInstruction; return Task.FromResult(ChunkEditResult.Fail(ReasonCode.ProviderUnavailable)); }
    }

    const string Body = "Alpha beta gamma delta. Epsilon zeta eta theta. Iota kappa lambda mu. Nu xi omicron pi.";

    static JsonObject Hello(int major = 1) => new() { ["client"] = "test", ["contract"] = new JsonObject { ["major"] = major, ["minor"] = 0 },
        ["surface"] = new JsonObject { ["rows"] = 2, ["cols"] = 2, ["maxCharsPerTile"] = 30, ["maxLines"] = 2 } };

    static SurfaceMessage Req(string name, JsonObject? body = null, string id = "c-1") => new(1, "req", id, name, false, body ?? new JsonObject());

    static async Task<(SurfaceEndpoint Ep, FakeHost Host)> Ready(ISelectedChunkEditor? editor = null)
    {
        var host = new FakeHost { Current = FakeHost.Text(Body) };
        var ep = new SurfaceEndpoint(host, editor ?? new UnavailableChunkEditor());
        var res = await ep.HandleAsync(Req("hello", Hello()), default);
        Assert.True(res.Body!["ok"]!.GetValue<bool>());
        return (ep, host);
    }

    [Fact]
    public async Task Hello_negotiates_capabilities_and_rejects_a_different_major_version()
    {
        var (ep, _) = await Ready();
        var again = await ep.HandleAsync(Req("hello", Hello()), default);
        var caps = again.Body!["capabilities"]!;
        Assert.True(caps["lens.grid"]!.GetValue<bool>());
        Assert.False(caps["lens.focus"]!.GetValue<bool>());
        Assert.False(caps["pack.set"]!.GetValue<bool>());
        Assert.False(caps["record.hold"]!.GetValue<bool>());
        Assert.Contains("selection.step", again.Body["intents"]!.AsArray().Select(n => n!.GetValue<string>()));

        var bad = new SurfaceEndpoint(new FakeHost(), new UnavailableChunkEditor());
        var mismatch = await bad.HandleAsync(Req("hello", Hello(2)), default);
        Assert.Equal("version_mismatch", mismatch.Body!["code"]!.GetValue<string>());
        Assert.Equal("version_mismatch", (await bad.HandleAsync(Req("lens.page"), default)).Body!["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task Requests_before_hello_are_refused_and_unknown_intents_are_unsupported()
    {
        var ep = new SurfaceEndpoint(new FakeHost(), new UnavailableChunkEditor());
        Assert.Equal("bad_request", (await ep.HandleAsync(Req("lens.page"), default)).Body!["code"]!.GetValue<string>());
        var (ready, _) = await Ready();
        Assert.Equal("unsupported", (await ready.HandleAsync(Req("nope.nothing"), default)).Body!["code"]!.GetValue<string>());
        Assert.Equal("listening", (await ready.HandleAsync(Req("record.toggle"), default)).Body!["state"]!.GetValue<string>());
    }

    [Fact]
    public async Task Subscribing_to_the_lens_returns_a_sensitive_snapshot_and_pushes_changes()
    {
        var (ep, host) = await Ready();
        var snap = await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "lens" }), default);
        Assert.True(snap.Sensitive);
        Assert.Equal("Alpha beta gamma delta.", snap.Body!["cells"]![0]!["text"]!.GetValue<string>());
        Assert.Equal("selected", snap.Body["cells"]![0]!["role"]!.GetValue<string>());

        string next = "Brand new text. It has two sentences.";
        host.Current = FakeHost.Text(next);
        Assert.True(ep.Refresh());
        Assert.True(ep.Pending.TryDequeue(out var ev));
        Assert.Equal("view.changed", ev.Name);
        Assert.True(ev.Sensitive);
        Assert.False(ep.Refresh());
    }

    [Fact]
    public async Task Selection_intents_move_extend_and_report_the_selection_without_text()
    {
        var (ep, _) = await Ready();
        await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "lens" }), default);
        var step = await ep.HandleAsync(Req("selection.step", new() { ["delta"] = 2 }), default);
        Assert.True(step.Body!["ok"]!.GetValue<bool>());
        Assert.Equal(2, step.Body["startIndex"]!.GetValue<int>());
        Assert.False(step.Sensitive);
        Assert.DoesNotContain("Alpha", step.ToLine());
        var ext = await ep.HandleAsync(Req("selection.extend", new() { ["chunkId"] = step.Body["activeChunkId"]!.GetValue<string>() }), default);
        Assert.True(ext.Body!["ok"]!.GetValue<bool>());
        var bad = await ep.HandleAsync(Req("selection.set", new() { ["chunkId"] = "zzz" }), default);
        Assert.Equal("stale_selection", bad.Body!["code"]!.GetValue<string>());
        Assert.True(bad.Body["selected"]!.GetValue<bool>());   // nearest equivalent comes back with the error
    }

    [Fact]
    public async Task Copy_and_insert_use_the_selected_text_and_never_text_from_the_surface()
    {
        var (ep, host) = await Ready();
        await ep.HandleAsync(Req("selection.step", new() { ["delta"] = 1 }), default);
        var copy = await ep.HandleAsync(Req("selection.copy"), default);
        var ins = await ep.HandleAsync(Req("selection.insert", new() { ["text"] = "INJECTED" }), default);
        Assert.True(copy.Body!["ok"]!.GetValue<bool>());
        Assert.True(ins.Body!["ok"]!.GetValue<bool>());
        Assert.Equal("Epsilon zeta eta theta.", host.Copied.Single());
        Assert.Equal("Epsilon zeta eta theta.", host.Inserted.Single());
        Assert.Contains(ep.Pending, e => e.Name == "insertion.result");
    }

    [Fact]
    public async Task Insert_is_refused_for_a_protected_target_and_privacy_blank_hides_cells()
    {
        var host = new FakeHost { Current = FakeHost.Text(Body, prot: true), PrivacyBlank = true };
        var ep = new SurfaceEndpoint(host, new UnavailableChunkEditor());
        await ep.HandleAsync(Req("hello", Hello()), default);
        var snap = await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "lens" }), default);
        Assert.DoesNotContain("Alpha", snap.ToLine());
        Assert.Equal("protected_target", (await ep.HandleAsync(Req("selection.insert"), default)).Body!["code"]!.GetValue<string>());
        Assert.Empty(host.Inserted);
    }

    sealed class Shout : ISelectedChunkEditor
    {
        public Task<ChunkEditResult> EditAsync(ChunkEditRequest r, TargetInfo d, CancellationToken ct) =>
            Task.FromResult(new ChunkEditResult(true, new(Guid.NewGuid(), r.Chunk, r.SourceText.ToUpperInvariant(), r.SpokenInstruction, ProviderId.Other, default), ReasonCode.None));
    }

    [Fact]
    public async Task Transform_returns_a_derived_ref_and_leaves_the_source_alone()
    {
        var (ep, host) = await Ready(new Shout());
        var res = await ep.HandleAsync(Req("selection.transform", new() { ["instruction"] = "shout" }), default);
        Assert.True(res.Sensitive);
        Assert.Equal("ALPHA BETA GAMMA DELTA.", res.Body!["text"]!.GetValue<string>());
        Assert.StartsWith("derived:", res.Body["textRef"]!["field"]!.GetValue<string>());
        Assert.Equal(Body, host.Current!.Text);
        var none = await (await Ready()).Ep.HandleAsync(Req("selection.transform", new() { ["instruction"] = "x" }), default);
        Assert.Equal("unavailable", none.Body!["code"]!.GetValue<string>());
    }

    [Fact]
    public void Oversized_and_malformed_lines_do_not_parse()
    {
        Assert.Null(SurfaceMessage.TryParse("{not json"));
        Assert.Null(SurfaceMessage.TryParse("{}"));
        Assert.Null(SurfaceMessage.TryParse(new string('x', SurfaceMessage.MaxBytes + 1)));
        Assert.NotNull(SurfaceMessage.TryParse("""{"v":1,"kind":"req","id":"a","name":"ping","sensitive":false}"""));
    }
}

public class SurfacePipeTests
{
    [Fact]
    public async Task Hello_lens_and_a_pushed_change_round_trip_over_a_current_user_pipe()
    {
        string name = "ht-test-" + Guid.NewGuid().ToString("N")[..10];
        var host = new FakeHost { Current = FakeHost.Text("One two three. Four five six. Seven eight nine.") };
        var traces = new List<string>();
        await using var server = new SurfacePipeServer(name, () => new SurfaceEndpoint(host, new UnavailableChunkEditor()), traces.Add);
        server.Start();

        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await client.ConnectAsync(cts.Token);
        var reader = new StreamReader(client, new UTF8Encoding(false));
        var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };

        async Task<SurfaceMessage> Call(string name2, JsonObject body, string id)
        {
            await writer.WriteLineAsync(new SurfaceMessage(1, "req", id, name2, false, body).ToLine());
            while (true)
            {
                var m = SurfaceMessage.TryParse((await reader.ReadLineAsync(cts.Token))!)!;
                if (m.Kind == "res" && m.Id == id) return m;
            }
        }

        var hello = await Call("hello", new() { ["contract"] = new JsonObject { ["major"] = 1, ["minor"] = 0 }, ["surface"] = new JsonObject { ["rows"] = 1, ["cols"] = 3 } }, "1");
        Assert.True(hello.Body!["ok"]!.GetValue<bool>());
        var lens = await Call("view.subscribe", new() { ["view"] = "lens" }, "2");
        Assert.Equal(3, lens.Body!["cells"]!.AsArray().Count);
        Assert.True(lens.Sensitive);

        host.Current = FakeHost.Text("Changed text arrives now.");
        await server.NotifyChangedAsync(cts.Token);
        SurfaceMessage? pushed;
        do { pushed = SurfaceMessage.TryParse((await reader.ReadLineAsync(cts.Token))!); } while (pushed!.Kind != "evt");
        Assert.Equal("view.changed", pushed.Name);

        Assert.All(traces, t => { Assert.DoesNotContain("One two", t); Assert.DoesNotContain("Changed text", t); });
    }

    [Fact]
    public async Task A_new_surface_replaces_a_stale_one_instead_of_waiting_behind_it()
    {
        string name = "ht-test-" + Guid.NewGuid().ToString("N")[..10];
        await using var server = new SurfacePipeServer(name, () => new SurfaceEndpoint(new FakeHost(), new UnavailableChunkEditor()));
        server.Start();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var first = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await first.ConnectAsync(cts.Token); // stays connected and silent: a stuck client
        await using var second = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await second.ConnectAsync(cts.Token);
        var reader = new StreamReader(second, new UTF8Encoding(false));
        var writer = new StreamWriter(second, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        await writer.WriteLineAsync(new SurfaceMessage(1, "req", "1", "ping", false, new JsonObject()).ToLine());
        var pong = SurfaceMessage.TryParse((await reader.ReadLineAsync(cts.Token))!)!;
        Assert.Equal("ping", pong.Name);
        Assert.True(pong.Body!["ok"]!.GetValue<bool>());
        // the old one was cut: reading it ends
        var buf = new byte[16];
        Assert.Equal(0, await first.ReadAsync(buf, cts.Token));
    }

    [Fact]
    public async Task A_garbage_line_gets_bad_request_and_the_connection_survives()
    {
        string name = "ht-test-" + Guid.NewGuid().ToString("N")[..10];
        await using var server = new SurfacePipeServer(name, () => new SurfaceEndpoint(new FakeHost(), new UnavailableChunkEditor()));
        server.Start();
        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await client.ConnectAsync(cts.Token);
        var reader = new StreamReader(client); var writer = new StreamWriter(client) { AutoFlush = true, NewLine = "\n" };
        await writer.WriteLineAsync("garbage");
        Assert.Contains("bad_request", (await reader.ReadLineAsync(cts.Token))!);
        await writer.WriteLineAsync("""{"v":1,"kind":"req","id":"p","name":"ping","sensitive":false}""");
        Assert.Contains("\"id\":\"p\"", (await reader.ReadLineAsync(cts.Token))!);
    }

    [Fact]
    public void Pipe_names_are_stable_per_user_and_hide_the_sid()
    {
        string a = SurfacePipeServer.NameFor("S-1-5-21-123"), b = SurfacePipeServer.NameFor("S-1-5-21-123");
        Assert.Equal(a, b);
        Assert.DoesNotContain("S-1-5", a);
        Assert.NotEqual(a, SurfacePipeServer.NameFor("S-1-5-21-124"));
    }
}
