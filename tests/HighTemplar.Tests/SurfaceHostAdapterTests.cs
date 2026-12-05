using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HighTemplar.Application;
using HighTemplar.Engine;
using HighTemplar.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HighTemplar.Tests;

/// <summary>The real <see cref="SurfaceHostAdapter"/> inside the real container. It had no tests of its own before the 2026-12-05 repair pass.</summary>
public sealed class HostRig : IDisposable
{
    public TempDir Dir { get; } = new();
    public Rig Rig { get; } = new(Rig.OneUtterance());
    public ITranscriptStore Store { get; }
    public ServiceProvider Services { get; }
    public SurfaceHostAdapter Host { get; }
    public int OpenedApp, OpenedLogs;

    public HostRig(ITranscriptStore? store = null, Func<HostRig, IEnumerable<Transcript>>? seed = null)
    {
        Store = store ?? Rig.Store;
        var services = new ServiceCollection();
        services.AddSingleton<IAudioSource>(Rig.Mic);
        services.AddSingleton<ITargetService>(Rig.Targets);
        services.AddSingleton<IInsertionService>(Rig.Insertion);
        services.AddSingleton(Store);
        services.AddSingleton<IClock>(Rig.Clock);
        services.AddHighTemplarPersistence(Dir.Path, new XorProtector());
        services.AddHighTemplarApplication(Dir.File("Offline"));
        Services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
        if (seed is not null) foreach (var t in seed(this)) Store.SaveAsync(t, default).GetAwaiter().GetResult();
        Host = new SurfaceHostAdapter(Services.GetRequiredService<DictationService>(), Services.GetRequiredService<RecentTranscripts>(), Store,
            Services.GetRequiredService<IUsageMeter>(), Services.GetRequiredService<ISettingsSource>(), Services.GetRequiredService<IInsertionService>(),
            Services.GetRequiredService<ITargetService>(), Services.GetRequiredService<IClock>(), _ => OpenedApp++, () => OpenedLogs++);
    }

    public DictationStateMachine Machine => Services.GetRequiredService<DictationCoordinator>().Machine;

    public static Transcript Take(string raw, int minute, string? transformed = null, InsertionRecord? last = null, Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(), TakeId = Guid.NewGuid(), Captured = new DateTimeOffset(2026, 12, 5, 12, minute, 0, TimeSpan.Zero), RawText = raw,
        TransformedText = transformed, Mode = DictationMode.Clean, Transform = transformed is null ? TransformOutcome.NotAttempted : TransformOutcome.Succeeded,
        Provider = ProviderId.Groq, TargetApp = "notepad", LastInsertion = last
    };

    public void Dispose() { Services.Dispose(); Dir.Dispose(); }
}

public class SurfaceHostAdapterTests
{
    [Fact]
    public async Task A_take_dictated_at_a_protected_field_shows_bullets_in_previews_and_lens_cells()
    {
        using var rig = new HostRig(seed: _ => [HostRig.Take("synthetic secret words here", 1, last: new(InsertionOutcome.Refused, ReasonCode.TargetProtectedField, InsertionStrategy.None, DateTimeOffset.UnixEpoch))]);
        var takes = rig.Host.ViewSnapshot("takes")!["takes"]!.AsArray();
        Assert.Equal("•••", takes[0]!["preview"]!.GetValue<string>());
        var active = rig.Host.Active()!;
        Assert.True(active.Protected);
        var ep = new SurfaceEndpoint(rig.Host, new UnavailableChunkEditor());
        await ep.HandleAsync(new(1, "req", "h", "hello", false, new JsonObject { ["contract"] = new JsonObject { ["major"] = 1 } }), default);
        var lens = await ep.HandleAsync(new(1, "req", "l", "view.subscribe", false, new JsonObject { ["view"] = "lens" }), default);
        var cell = lens.Body!["cells"]![0]!;
        Assert.Equal("•••", cell["text"]!.GetValue<string>());
        Assert.DoesNotContain("synthetic", lens.Body.ToJsonString());
    }

    [Fact]
    public void Live_means_the_newest_text_is_being_rewritten_not_that_an_earlier_take_is_old_while_the_next_is_transcribed()
    {
        using var rig = new HostRig(seed: _ => [HostRig.Take("An earlier finished take.", 1)]);
        rig.Machine.Transition(DictationState.Arming);
        rig.Machine.Transition(DictationState.Listening);
        rig.Machine.Transition(DictationState.Segmenting);
        rig.Machine.Transition(DictationState.Transcribing);
        Assert.False(rig.Host.Active()!.Live);
        rig.Machine.Transition(DictationState.Transforming);
        // Live now follows the take id the coordinator is processing, not the global state. Hand-driving the machine names no current take,
        // so the earlier finished take is not live (the end-to-end case is in Pass2EngineLiveTests).
        Assert.False(rig.Host.Active()!.Live);
    }

    sealed class GatedStore : ITranscriptStore
    {
        public readonly Transcript Old, New;
        public readonly TaskCompletionSource ReleaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls;
        public GatedStore(Transcript o, Transcript n) { Old = o; New = n; }
        public Task SaveAsync(Transcript t, CancellationToken ct) => Task.CompletedTask;
        public Task<Transcript?> GetAsync(Guid id, CancellationToken ct) => Task.FromResult<Transcript?>(id == New.Id ? New : Old);
        public async Task<IReadOnlyList<Transcript>> RecentAsync(int count, CancellationToken ct)
        {
            if (Interlocked.Increment(ref calls) == 1) { await ReleaseFirst.Task; return [Old]; } // the slow, older read
            return [New];
        }
    }

    [Fact]
    public async Task A_slow_older_reload_cannot_put_a_stale_list_back_over_a_newer_one()
    {
        var oldT = HostRig.Take("Old take text.", 1); var newT = HostRig.Take("New take text.", 2);
        var store = new GatedStore(oldT, newT);
        using var rig = new HostRig(store); // constructor starts reload #1, which waits on the gate
        await rig.Host.InsertAsync("New take text.", newT.Id, default); // saves and starts reload #2, which returns at once
        await Task.Delay(100);
        Assert.Equal(newT.Id, rig.Host.Active()!.Ref.TranscriptId);
        store.ReleaseFirst.SetResult();
        await Task.Delay(150);
        Assert.Equal(newT.Id, rig.Host.Active()!.Ref.TranscriptId);
    }

    [Fact]
    public async Task A_surface_insertion_is_recorded_on_the_transcript_and_a_protected_destination_is_held_not_typed()
    {
        var t = HostRig.Take("Insert me please.", 1);
        using var rig = new HostRig(seed: _ => [t]);
        var ok = await rig.Host.InsertAsync(t.BestText, t.Id, default);
        Assert.Equal(InsertionOutcome.Confirmed, ok.Outcome);
        Assert.Equal(InsertionOutcome.Confirmed, rig.Rig.Store.Items.Single(x => x.Id == t.Id).LastInsertion!.Outcome);

        rig.Rig.Targets.Captured = rig.Rig.Targets.Captured with { IsProtectedField = true };
        rig.Rig.Insertion.Inserted.Clear();
        var refused = await rig.Host.InsertAsync(t.BestText, t.Id, default);
        Assert.Equal(InsertionOutcome.Held, refused.Outcome);
        Assert.Equal(ReasonCode.TargetProtectedField, refused.Reason);
        Assert.Empty(rig.Rig.Insertion.Inserted);
    }
}

public class SurfaceIntentConformanceTests
{
    static async Task<(SurfaceEndpoint Ep, HostRig Rig, Transcript A, Transcript B)> Ready()
    {
        var a = HostRig.Take("Older synthetic take text.", 1); var b = HostRig.Take("Newer synthetic take text.", 2);
        var rig = new HostRig(seed: _ => [a, b]);
        var ep = new SurfaceEndpoint(rig.Host, new UnavailableChunkEditor());
        await ep.HandleAsync(new(1, "req", "h", "hello", false, new JsonObject { ["contract"] = new JsonObject { ["major"] = 1 } }), default);
        return (ep, rig, a, b);
    }

    static SurfaceMessage Req(string name, JsonObject body) => new(1, "req", "r-" + name, name, false, body);

    [Fact]
    public async Task transcript_select_shows_the_picked_take_until_a_new_take_finishes()
    {
        var (ep, rig, older, newer) = await Ready();
        using var _r = rig;
        Assert.Equal(newer.Id, rig.Host.Active()!.Ref.TranscriptId);
        var ok = await ep.HandleAsync(Req("transcript.select", new() { ["id"] = older.Id.ToString() }), default);
        Assert.True(ok.Body!["ok"]!.GetValue<bool>());
        Assert.Equal(older.Id, rig.Host.Active()!.Ref.TranscriptId);
        Assert.Equal(older.Id.ToString(), rig.Host.ViewSnapshot("session")!["activeTranscriptId"]!.GetValue<string>());
        var missing = await ep.HandleAsync(Req("transcript.select", new() { ["id"] = Guid.NewGuid().ToString() }), default);
        Assert.False(missing.Body!["ok"]!.GetValue<bool>());
        Assert.Equal("not_found", missing.Body["code"]!.GetValue<string>());
        var bad = await ep.HandleAsync(Req("transcript.select", new() { ["id"] = "not-a-guid" }), default);
        Assert.Equal("bad_request", bad.Body!["code"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(13)]
    [InlineData("13")]
    [InlineData("tight")]
    public async Task mode_select_accepts_the_published_number_the_number_as_text_or_the_name(object mode)
    {
        var (ep, rig, _, _) = await Ready();
        using var _r = rig;
        JsonNode node = mode is int i ? JsonValue.Create(i)! : JsonValue.Create((string)mode)!;
        var res = await ep.HandleAsync(Req("mode.select", new() { ["mode"] = node }), default);
        Assert.True(res.Body!["ok"]!.GetValue<bool>());
        Assert.Equal(13, rig.Host.ViewSnapshot("session")!["mode"]!.GetValue<int>());
    }

    [Fact]
    public async Task An_unknown_mode_is_a_bad_request_not_a_success_that_says_no()
    {
        var (ep, rig, _, _) = await Ready();
        using var _r = rig;
        var res = await ep.HandleAsync(Req("mode.select", new() { ["mode"] = "nonsense" }), default);
        Assert.False(res.Body!["ok"]!.GetValue<bool>());
        Assert.Equal("bad_request", res.Body["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task Highlight_is_unavailable_and_hold_is_unsupported_never_a_silent_success()
    {
        var (ep, rig, _, _) = await Ready();
        using var _r = rig;
        Assert.Equal("unavailable", (await ep.HandleAsync(Req("selection.highlight", new()), default)).Body!["code"]!.GetValue<string>());
        Assert.Equal("unsupported", (await ep.HandleAsync(Req("record.hold.start", new()), default)).Body!["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_copy_or_insert_that_did_not_land_is_an_error_response()
    {
        var (ep, rig, older, _) = await Ready();
        using var _r = rig;
        rig.Rig.Targets.Captured = rig.Rig.Targets.Captured with { IsProtectedField = true };
        var res = await ep.HandleAsync(Req("transcript.insert", new() { ["id"] = older.Id.ToString() }), default);
        Assert.False(res.Body!["ok"]!.GetValue<bool>());
        Assert.Equal("protected_target", res.Body["code"]!.GetValue<string>());
        Assert.Empty(rig.Rig.Insertion.Inserted);
        var copy = await ep.HandleAsync(Req("transcript.copy", new() { ["id"] = older.Id.ToString() }), default);
        Assert.True(copy.Body!["ok"]!.GetValue<bool>());
    }
}

public class SurfaceContractFixtureTests
{
    static string FixtureDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "docs", "contracts"))) return Path.Combine(d.FullName, "docs", "contracts", "fixtures");
        throw new DirectoryNotFoundException("docs/contracts not found above the test binaries.");
    }

    static string Normalize(JsonNode body)
    {
        string json = body.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).Replace("\r\n", "\n");
        json = Regex.Replace(json, "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", "<guid>");
        json = Regex.Replace(json, "\"c[0-9a-f]{8}\"", "\"<chunk>\"");
        json = Regex.Replace(json, "\"version\": \"[0-9a-f]{8}\"", "\"version\": \"<version>\"");
        return json + "\n";
    }

    /// <summary>
    /// The shapes the real host publishes, as files. Logi Cool J's parser tests read the same files, so the two repositories can no
    /// longer drift apart unnoticed. Set HT_UPDATE_FIXTURES=1 to rewrite them after an intended contract change.
    /// </summary>
    [Fact]
    public async Task The_real_host_publishes_exactly_the_documented_snapshot_shapes()
    {
        using var rig = new HostRig(seed: _ =>
        [
            HostRig.Take("Synthetic first take. It has two sentences.", 1, last: new(InsertionOutcome.Unconfirmed, ReasonCode.None, InsertionStrategy.ClipboardPaste, DateTimeOffset.UnixEpoch)),
            HostRig.Take("Synthetic second take for the keypad grid. It is long enough to need a few cells. Third sentence here.", 2, transformed: "Synthetic second take for the keypad grid. It is long enough to need a few cells. Third sentence here!")
        ]);
        var ep = new SurfaceEndpoint(rig.Host, new UnavailableChunkEditor());
        await ep.HandleAsync(new(1, "req", "h", "hello", false, new JsonObject
        {
            ["contract"] = new JsonObject { ["major"] = 1, ["minor"] = 0 }, ["surface"] = new JsonObject { ["rows"] = 2, ["cols"] = 2, ["maxCharsPerTile"] = 34, ["maxLines"] = 3 }
        }), default);

        var shapes = new Dictionary<string, JsonNode>();
        foreach (var view in new[] { "service", "session", "modes", "takes", "usage", "lens", "selection" })
        {
            var res = await ep.HandleAsync(new(1, "req", "s-" + view, "view.subscribe", false, new JsonObject { ["view"] = view }), default);
            Assert.True(res.Body!["ok"]!.GetValue<bool>(), view);
            var body = res.Body.DeepClone().AsObject(); body.Remove("ok");
            shapes[view] = body;
        }

        string dir = FixtureDir();
        bool update = Environment.GetEnvironmentVariable("HT_UPDATE_FIXTURES") == "1";
        if (update) Directory.CreateDirectory(dir);
        foreach (var (view, body) in shapes)
        {
            string path = Path.Combine(dir, $"view.{view}.json"), actual = Normalize(body);
            if (update) File.WriteAllText(path, actual, new System.Text.UTF8Encoding(false));
            else Assert.True(File.Exists(path), $"Missing fixture {path}. Run once with HT_UPDATE_FIXTURES=1.");
            Assert.Equal(File.ReadAllText(path).Replace("\r\n", "\n"), actual);
        }
    }
}
