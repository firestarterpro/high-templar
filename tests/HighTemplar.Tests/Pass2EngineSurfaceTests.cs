using System.Text.Json.Nodes;
using HighTemplar.Engine;
using Xunit;

namespace HighTemplar.Tests;

/// <summary>Scriptable host for endpoint tests: whatever the test sets as <see cref="ActiveFn"/> is what the surface sees.</summary>
sealed class Pass2EngineHost : ISurfaceHost
{
    public Func<SurfaceText?> ActiveFn { get; set; } = () => null;
    public bool PrivacyBlank { get; set; }
    public void SetPrivacyBlank(bool on) => PrivacyBlank = on;
    public DerivedStore Derived { get; } = new();
    public List<string> Inserted { get; } = [];
    public SurfaceText? Active() => ActiveFn();
    public SurfaceText? Find(Guid id, string field) => null;
    public Task<InsertionResult> CopyAsync(string t, CancellationToken ct) =>
        Task.FromResult(new InsertionResult(InsertionOutcome.CopiedOnly, ReasonCode.CopiedOnly, InsertionStrategy.CopyOnly));
    public Task<InsertionResult> InsertAsync(string t, Guid id, CancellationToken ct)
    {
        Inserted.Add(t);
        return Task.FromResult(new InsertionResult(InsertionOutcome.Confirmed, ReasonCode.None, InsertionStrategy.ClipboardPaste));
    }
    public Task<JsonObject?> HandleIntentAsync(string name, JsonObject body, CancellationToken ct) => Task.FromResult<JsonObject?>(null);
}

sealed class Pass2EngineEditor : ISelectedChunkEditor
{
    public List<string> Instructions { get; } = [];
    public Task<ChunkEditResult> EditAsync(ChunkEditRequest r, TargetInfo destination, CancellationToken ct)
    {
        Instructions.Add(r.SpokenInstruction);
        if (destination.IsProtectedField) return Task.FromResult(ChunkEditResult.Fail(ReasonCode.TargetProtectedField));
        return Task.FromResult(new ChunkEditResult(true, new(Guid.NewGuid(), r.Chunk, "edited text", r.SpokenInstruction, ProviderId.Groq, DateTimeOffset.UnixEpoch), ReasonCode.None));
    }
}

public class Pass2EngineSurfaceTests
{
    static readonly Guid Id = Guid.Parse("22222222-2222-2222-2222-222222222222");

    static SurfaceMessage Req(string name, JsonObject? body = null) => new(1, "req", "r-" + name, name, false, body ?? new JsonObject());

    static SurfaceText Text(string text, bool live = false, bool prot = false) => new(TextRef.For(Id, "raw", text), text, live, prot);

    static async Task<SurfaceEndpoint> Ready(Pass2EngineHost host, ISelectedChunkEditor? editor = null)
    {
        var ep = new SurfaceEndpoint(host, editor ?? new UnavailableChunkEditor());
        var hello = await ep.HandleAsync(Req("hello", new() { ["contract"] = new JsonObject { ["major"] = 1 } }), default);
        Assert.True(hello.Body!["ok"]!.GetValue<bool>());
        return ep;
    }

    static string Code(SurfaceMessage m) => m.Body!["code"]!.GetValue<string>();

    // ---- S2b: live on the same text must be republished ----

    [Fact]
    public async Task A_live_change_on_the_same_text_is_published_to_the_lens()
    {
        bool live = true;
        var host = new Pass2EngineHost { ActiveFn = () => Text("Raw words are being rewritten right now.", live) };
        var ep = await Ready(host);
        var snap = await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "lens" }), default);
        Assert.True(snap.Body!["live"]!.GetValue<bool>());
        while (ep.Pending.TryDequeue(out _)) { }

        live = false; // the rewrite was cancelled or failed: same text, same ref
        Assert.True(ep.Refresh());
        Assert.True(ep.Pending.TryDequeue(out var evt));
        Assert.Equal("view.changed", evt!.Name);
        Assert.Equal("lens", evt.Body!["view"]!.GetValue<string>());
        Assert.False(evt.Body["body"]!["live"]!.GetValue<bool>());
        Assert.True(evt.Sensitive);

        live = true;
        Assert.True(ep.Refresh());
        Assert.True(ep.Pending.TryDequeue(out var again));
        Assert.True(again!.Body!["body"]!["live"]!.GetValue<bool>());

        Assert.False(ep.Refresh()); // nothing changed: nothing is queued
        Assert.False(ep.Pending.TryDequeue(out _));
    }

    [Fact]
    public async Task A_live_change_keeps_the_selection_and_page()
    {
        bool live = true;
        var host = new Pass2EngineHost { ActiveFn = () => Text("One sentence here. Two sentence here. Three sentence here. Four sentence here. Five.", live) };
        var ep = await Ready(host);
        await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "lens" }), default);
        await ep.HandleAsync(Req("selection.step", new() { ["delta"] = 2 }), default);
        var before = (await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "selection" }), default)).Body!["activeChunkId"]!.GetValue<string>();
        live = false;
        ep.Refresh();
        var after = (await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "selection" }), default)).Body!["activeChunkId"]!.GetValue<string>();
        Assert.Equal(before, after);
    }

    // ---- NEW-S2-protected-not-republished ----

    [Fact]
    public async Task A_take_that_gains_the_protected_mark_after_it_was_shown_is_republished_masked()
    {
        bool prot = false;
        var host = new Pass2EngineHost { ActiveFn = () => Text("synthetic secret words here", prot: prot) };
        var ep = await Ready(host);
        var snap = await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "lens" }), default);
        Assert.Contains("synthetic", snap.Body!.ToJsonString());
        while (ep.Pending.TryDequeue(out _)) { }

        prot = true;
        Assert.True(ep.Refresh());
        Assert.True(ep.Pending.TryDequeue(out var evt));
        var json = evt!.Body!.ToJsonString();
        Assert.DoesNotContain("synthetic", json);
        var texts = evt.Body["body"]!["cells"]!.AsArray().Select(c => c!["text"]!.GetValue<string>()).Where(t => t.Length > 0).ToList();
        Assert.NotEmpty(texts);
        Assert.All(texts, t => Assert.Equal("•••", t));
    }

    // ---- NEW-lens-flag-source ----

    [Fact]
    public async Task The_masking_flag_belongs_to_the_loaded_text_not_to_a_later_host_lookup()
    {
        int calls = 0;
        var secret = Text("synthetic protected words", prot: true);
        var other = new SurfaceText(TextRef.For(Guid.NewGuid(), "raw", "A different unprotected take."), "A different unprotected take.", false, false);
        // The first lookup loads the protected take; every later lookup returns another, unprotected one (the shown take changed on another thread).
        var host = new Pass2EngineHost { ActiveFn = () => ++calls == 1 ? secret : other };
        var ep = await Ready(host);
        var snap = await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "lens" }), default);
        var json = snap.Body!.ToJsonString();
        Assert.DoesNotContain("synthetic", json);
        Assert.All(snap.Body["cells"]!.AsArray().Where(c => c!["text"]!.GetValue<string>().Length > 0), c => Assert.Equal("•••", c!["text"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Insert_and_transform_refuse_a_protected_text_using_the_flag_loaded_with_it()
    {
        var host = new Pass2EngineHost { ActiveFn = () => Text("synthetic protected words", prot: true) };
        var editor = new Pass2EngineEditor();
        var ep = await Ready(host, editor);
        await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "lens" }), default);
        Assert.Equal("protected_target", Code(await ep.HandleAsync(Req("selection.insert"), default)));
        Assert.Empty(host.Inserted);
        Assert.Equal("protected_target", Code(await ep.HandleAsync(Req("selection.transform", new() { ["mode"] = "Tight" }), default)));
        Assert.True((await ep.HandleAsync(Req("selection.copy"), default)).Body!["ok"]!.GetValue<bool>()); // copy stays an explicit owner action
    }

    // ---- S1.a / NEW-2: tolerant readers ----

    [Theory]
    [InlineData(13)]
    [InlineData("13")]
    [InlineData("Tight")]
    [InlineData("tight")]
    public async Task selection_transform_resolves_a_numeric_or_named_mode_to_the_mode_name(object mode)
    {
        var host = new Pass2EngineHost { ActiveFn = () => Text("Some synthetic words to transform here.") };
        var editor = new Pass2EngineEditor();
        var ep = await Ready(host, editor);
        await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "lens" }), default);
        JsonNode node = mode is int i ? JsonValue.Create(i)! : JsonValue.Create((string)mode)!;
        var res = await ep.HandleAsync(Req("selection.transform", new() { ["mode"] = node }), default);
        Assert.True(res.Body!["ok"]!.GetValue<bool>(), res.Body.ToJsonString());
        Assert.Contains("ight", Assert.Single(editor.Instructions)); // "Tight" (or the typed name), never "13"
        Assert.DoesNotContain("13", editor.Instructions[0]);
    }

    [Fact]
    public async Task selection_transform_with_an_unknown_numeric_mode_is_a_bad_request_and_free_text_still_works()
    {
        var host = new Pass2EngineHost { ActiveFn = () => Text("Some synthetic words to transform here.") };
        var editor = new Pass2EngineEditor();
        var ep = await Ready(host, editor);
        await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "lens" }), default);
        Assert.Equal("bad_request", Code(await ep.HandleAsync(Req("selection.transform", new() { ["mode"] = 9999 }), default)));
        Assert.Empty(editor.Instructions);
        var free = await ep.HandleAsync(Req("selection.transform", new() { ["mode"] = "make it shorter" }), default);
        Assert.True(free.Body!["ok"]!.GetValue<bool>());
        Assert.Equal("make it shorter", Assert.Single(editor.Instructions));
    }

    [Theory]
    [InlineData("selection.step", "delta", "x")]
    [InlineData("lens.page", "delta", "one")]
    public async Task A_field_of_the_wrong_type_is_a_bad_request_never_internal(string name, string field, string value)
    {
        var host = new Pass2EngineHost { ActiveFn = () => Text("Some synthetic words to page through here.") };
        var ep = await Ready(host);
        await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "lens" }), default);
        var res = await ep.HandleAsync(Req(name, new() { [field] = value }), default);
        Assert.False(res.Body!["ok"]!.GetValue<bool>());
        Assert.Equal("bad_request", Code(res));
        var structured = await ep.HandleAsync(Req(name, new() { [field] = new JsonObject() }), default);
        Assert.Equal("bad_request", Code(structured));
    }

    [Fact]
    public async Task Numeric_text_and_numbers_are_both_accepted_where_a_whole_number_is_expected()
    {
        var host = new Pass2EngineHost { ActiveFn = () => Text("One sentence here. Two sentence here. Three sentence here. Four sentence here. Five.") };
        var ep = await Ready(host);
        await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "lens" }), default);
        Assert.True((await ep.HandleAsync(Req("selection.step", new() { ["delta"] = "1" }), default)).Body!["ok"]!.GetValue<bool>());
        Assert.True((await ep.HandleAsync(Req("selection.step", new() { ["delta"] = 1 }), default)).Body!["ok"]!.GetValue<bool>());
        Assert.True((await ep.HandleAsync(Req("selection.step"), default)).Body!["ok"]!.GetValue<bool>()); // absent reads as 0
    }

    [Fact]
    public async Task View_names_and_privacy_flags_of_the_wrong_type_never_become_internal_errors()
    {
        var host = new Pass2EngineHost { ActiveFn = () => Text("Some synthetic words.") };
        var ep = await Ready(host);
        Assert.Equal("unsupported", Code(await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = 5 }), default)));
        Assert.Equal("unsupported", Code(await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = new JsonArray() }), default)));
        Assert.Equal("bad_request", Code(await ep.HandleAsync(Req("privacy.set", new() { ["on"] = "maybe" }), default)));
        Assert.True((await ep.HandleAsync(Req("privacy.set", new() { ["on"] = true }), default)).Body!["ok"]!.GetValue<bool>());
        Assert.True(host.PrivacyBlank);
        Assert.True((await ep.HandleAsync(Req("view.unsubscribe", new() { ["view"] = 7 }), default)).Body!["ok"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_malformed_hello_gets_a_response_not_a_thrown_exception()
    {
        var host = new Pass2EngineHost();
        var ep = new SurfaceEndpoint(host, new UnavailableChunkEditor());
        var badMajor = await ep.HandleAsync(Req("hello", new() { ["contract"] = new JsonObject { ["major"] = new JsonObject() } }), default);
        Assert.False(badMajor.Body!["ok"]!.GetValue<bool>());
        Assert.Equal("bad_request", Code(badMajor));
        var badRows = await ep.HandleAsync(Req("hello", new() { ["contract"] = new JsonObject { ["major"] = 1 }, ["surface"] = new JsonObject { ["rows"] = "lots" } }), default);
        Assert.Equal("bad_request", Code(badRows));
        Assert.False(ep.Greeted); // a bad hello never counts as greeting
        var textual = await ep.HandleAsync(Req("hello", new() { ["contract"] = new JsonObject { ["major"] = "1" }, ["surface"] = new JsonObject { ["rows"] = "2" } }), default);
        Assert.True(textual.Body!["ok"]!.GetValue<bool>());
        Assert.True(ep.Greeted);
        var wrongVersion = await ep.HandleAsync(Req("hello", new() { ["contract"] = new JsonObject { ["major"] = 2 } }), default);
        Assert.Equal("version_mismatch", Code(wrongVersion));
    }

    [Fact]
    public async Task A_protected_texts_version_does_not_reveal_a_hash_of_the_words()
    {
        var issuer = new ProtectedRefIssuer();
        var secret = issuer.Issue(Id, "raw", "hunter2");
        Assert.NotEqual(TextRef.VersionOf("hunter2"), secret.Version);
        Assert.Equal(secret, issuer.Issue(Id, "raw", "hunter2")); // stable for the same text, so stale-selection checks still work
        Assert.NotEqual(secret.Version, issuer.Issue(Id, "raw", "hunter3").Version);

        var host = new Pass2EngineHost { ActiveFn = () => new(TextRef.For(Id, "raw", "hunter2 is the password"), "hunter2 is the password", false, true) };
        var ep = await Ready(host);
        var snap = await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "lens" }), default);
        Assert.DoesNotContain(TextRef.VersionOf("hunter2 is the password"), snap.Body!.ToJsonString());
    }
}
