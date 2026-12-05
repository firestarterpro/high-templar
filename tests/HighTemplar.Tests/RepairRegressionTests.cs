using System.Text.Json.Nodes;
using HighTemplar.Engine;
using Xunit;

namespace HighTemplar.Tests;

/// <summary>
/// Regressions for defects that isolated green tests missed (2026-12-05 repair pass): each test fails on the code before the fix.
/// </summary>
public class CoordinatorLifecycleTests
{
    static async Task<SessionResult> RunToEnd(Rig rig)
    {
        var done = new TaskCompletionSource<SessionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Coordinator.SessionEnded += r => done.TrySetResult(r);
        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.Tap)).Ok);
        return await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_throwing_take_subscriber_does_not_wedge_the_session_or_leave_the_microphone_open()
    {
        var rig = new Rig(Rig.OneUtterance());
        rig.Coordinator.TakeCompleted += _ => throw new InvalidOperationException("ui handler blew up");
        var session = await RunToEnd(rig);
        Assert.Single(session.Takes);
        Assert.True(rig.Mic.Disposed);
        await Task.Delay(50);
        Assert.False(rig.Coordinator.IsActive);
        // a new session can start: it was never stuck at "already running"
        var again = await rig.Coordinator.StartAsync(RecordingStyle.Tap);
        Assert.True(again.Ok);
        await rig.Coordinator.CancelAsync();
    }

    [Fact]
    public async Task A_throwing_state_subscriber_does_not_break_the_take()
    {
        var rig = new Rig(Rig.OneUtterance());
        rig.Coordinator.Machine.Changed += _ => throw new InvalidOperationException("cue player failed");
        var session = await RunToEnd(rig);
        Assert.Equal(TakeOutcome.Inserted, Assert.Single(session.Takes).Outcome);
        Assert.Equal("Hello world.", rig.Insertion.Inserted.Single().Text);
    }

    [Fact]
    public async Task A_throwing_session_ended_subscriber_still_lets_the_session_finish_and_a_new_one_start()
    {
        var rig = new Rig(Rig.OneUtterance());
        var done = new TaskCompletionSource<SessionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Coordinator.SessionEnded += _ => throw new InvalidOperationException("subscriber");
        rig.Coordinator.SessionEnded += r => done.TrySetResult(r); // later subscribers still run
        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.Tap)).Ok);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(rig.Coordinator.IsActive);
    }

    sealed class ExplodingResolver : IModeResolver
    {
        public DictationMode Resolve(string raw, string app, DictationSettings settings) => throw new InvalidOperationException("resolver bug");
    }

    [Fact]
    public async Task An_unexpected_exception_in_one_take_fails_that_take_and_ends_the_session_cleanly()
    {
        var rig = new Rig(Rig.OneUtterance());
        var c = new DictationCoordinator(rig.Mic, rig.Stt, rig.Pipeline, rig.Store, rig.Targets, rig.Insertion, rig.Settings, new ExplodingResolver(),
            rig.Diagnostics, rig.Clock, rig.Retry, rig.Meter);
        var done = new TaskCompletionSource<SessionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        c.SessionEnded += r => done.TrySetResult(r);
        Assert.True((await c.StartAsync(RecordingStyle.Tap)).Ok);
        var session = await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var take = Assert.Single(session.Takes);
        Assert.Equal(TakeOutcome.Failed, take.Outcome);
        Assert.Equal(ReasonCode.InternalError, take.Reason);
        Assert.True(rig.Mic.Disposed);
        Assert.False(c.IsActive);
        Assert.Empty(rig.Insertion.Inserted);
    }

    [Fact]
    public async Task Throwing_diagnostics_never_breaks_dictation()
    {
        var rig = new Rig(Rig.OneUtterance());
        var c = new DictationCoordinator(rig.Mic, rig.Stt, rig.Pipeline, rig.Store, rig.Targets, rig.Insertion, rig.Settings, new DefaultModeResolver(),
            new ThrowingDiagnostics(), rig.Clock, rig.Retry, rig.Meter);
        var done = new TaskCompletionSource<SessionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        c.SessionEnded += r => done.TrySetResult(r);
        Assert.True((await c.StartAsync(RecordingStyle.Tap)).Ok);
        var session = await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(TakeOutcome.Inserted, Assert.Single(session.Takes).Outcome);
    }

    sealed class ThrowingDiagnostics : IDiagnostics { public void Record(DiagnosticEvent e) => throw new IOException("log disk full"); }

    [Fact]
    public async Task A_protection_unverified_destination_is_copied_not_typed()
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Targets.Observe = c => c with { ProtectionUnverified = true }));
        var session = await RunToEnd(rig);
        var take = Assert.Single(session.Takes);
        // the coordinator hands a degradable destination to the insertion service, which must copy only (see the Windows tests)
        Assert.Single(rig.Insertion.Inserted);
        Assert.True(rig.Insertion.Inserted[0].Target.ProtectionUnverified);
        var plan = InsertionPlanner.Plan(rig.Insertion.Inserted[0].Target, null, ClipboardPolicy.KeepDictatedText);
        Assert.Equal(InsertionStrategy.CopyOnly, plan.Strategy);
        Assert.Equal(ReasonCode.TargetProtectionUnverified, plan.Reason);
        Assert.NotEqual(TakeOutcome.Failed, take.Outcome);
    }
}

public class EndpointConcurrencyTests
{
    sealed class ChurningHost : ISurfaceHost
    {
        int n;
        public bool PrivacyBlank { get; private set; }
        public void SetPrivacyBlank(bool on) => PrivacyBlank = on;
        public IReadOnlyList<string> HostIntents => [];
        public DerivedStore Derived { get; } = new();
        public void Bump() => Interlocked.Increment(ref n);
        public SurfaceText? Active()
        {
            string text = $"Take number {n}. It has a second sentence. And a third one here.";
            return new(TextRef.For(Guid.Parse("22222222-2222-2222-2222-222222222222"), "raw", text), text, false, false);
        }
        public SurfaceText? Find(Guid id, string field) => Active();
        public Task<InsertionResult> CopyAsync(string t, CancellationToken ct) => Task.FromResult(new InsertionResult(InsertionOutcome.CopiedOnly, ReasonCode.CopiedOnly, InsertionStrategy.CopyOnly));
        public Task<InsertionResult> InsertAsync(string t, Guid id, CancellationToken ct) => Task.FromResult(new InsertionResult(InsertionOutcome.Confirmed, ReasonCode.None, InsertionStrategy.ClipboardPaste));
        public JsonObject? ViewSnapshot(string view) => view == "modes" ? new JsonObject { ["n"] = n } : null;
        public Task<JsonObject?> HandleIntentAsync(string name, JsonObject body, CancellationToken ct) => Task.FromResult<JsonObject?>(null);
    }

    static SurfaceMessage Req(string name, JsonObject? body, string id) => new(1, "req", id, name, false, body ?? new JsonObject());

    [Fact]
    public async Task Refreshes_from_app_threads_and_requests_from_the_pipe_thread_do_not_corrupt_the_endpoint()
    {
        var host = new ChurningHost();
        var ep = new SurfaceEndpoint(host, new UnavailableChunkEditor());
        await ep.HandleAsync(Req("hello", new() { ["contract"] = new JsonObject { ["major"] = 1, ["minor"] = 0 }, ["surface"] = new JsonObject { ["rows"] = 2, ["cols"] = 2 } }, "h"), default);
        await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "lens" }, "s1"), default);
        await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "modes" }, "s2"), default);
        await ep.HandleAsync(Req("view.subscribe", new() { ["view"] = "selection" }, "s3"), default);

        var errors = new List<Exception>();
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var notifiers = Enumerable.Range(0, 4).Select(n => Task.Run(() =>
        {
            try { while (!cts.IsCancellationRequested) { host.Bump(); ep.Refresh(); while (ep.Pending.TryDequeue(out var drop)) { } } }
            catch (Exception e) { lock (errors) errors.Add(e); }
        })).ToArray();
        var requester = Task.Run(async () =>
        {
            try
            {
                int i = 0;
                while (!cts.IsCancellationRequested)
                {
                    var r = await ep.HandleAsync(Req(i % 3 == 0 ? "selection.step" : i % 3 == 1 ? "lens.page" : "view.subscribe", new() { ["delta"] = 1, ["view"] = i % 2 == 0 ? "modes" : "lens" }, "r" + i++), default);
                    Assert.Equal("res", r.Kind);
                }
            }
            catch (Exception e) { lock (errors) errors.Add(e); }
        });
        await Task.WhenAll(notifiers.Append(requester));
        Assert.Empty(errors);
    }
}

public class StormLensRepairTests
{
    static readonly SurfaceMetrics M = new(2, 2, 34, 3);

    [Fact]
    public void A_different_transcript_starts_at_its_first_chunk_instead_of_inheriting_the_old_selection()
    {
        string a = string.Join(' ', Enumerable.Range(1, 30).Select(i => $"Alpha sentence {i} is here."));
        string b = string.Join(' ', Enumerable.Range(1, 30).Select(i => $"Bravo sentence {i} is here."));
        var l = new LensSession(M, true);
        var idA = Guid.NewGuid(); var idB = Guid.NewGuid();
        l.Load(TextRef.For(idA, "raw", a), a, false);
        l.Step(17);
        Assert.Equal(17, l.Selection!.EndIndex);
        l.Load(TextRef.For(idB, "raw", b), b, false);
        Assert.Equal(0, l.Selection!.StartIndex);
        Assert.Equal(0, l.Page(false, false).PageIndex);
    }

    [Fact]
    public void The_same_transcript_gaining_a_transformed_version_still_carries_the_selection()
    {
        string raw = string.Join(' ', Enumerable.Range(1, 30).Select(i => $"Sentence {i} is here and is long enough."));
        var id = Guid.NewGuid();
        var l = new LensSession(M, true);
        l.Load(TextRef.For(id, "raw", raw), raw, false);
        l.Step(9);
        string transformed = raw + " One more.";
        Assert.True(l.Load(TextRef.For(id, "transformed", transformed), transformed, false));
        Assert.True(l.Selection!.EndIndex >= 8);
    }

    [Fact]
    public void Relayout_after_blank_text_does_not_leave_a_selection_pointing_past_the_end()
    {
        var l = new LensSession(M, true);
        l.Load(TextRef.For(Guid.NewGuid(), "raw", " "), " ", false);
        l.Relayout(new(3, 3, 20, 2));
        Assert.Null(l.Selection);
        Assert.Equal(0, l.ChunkCount);
        _ = l.Page(false, false);
    }

    [Fact]
    public void Tile_text_has_no_line_breaks_and_never_ends_inside_a_surrogate_pair()
    {
        var chunks = StormChunker.Chunk("first line\nsecond   line\r\nthird\tline here.", "v", new(3, 3, 60, 3));
        Assert.All(chunks, c => { Assert.DoesNotContain('\n', c.Text); Assert.DoesNotContain('\r', c.Text); Assert.DoesNotContain("  ", c.Text); });
        string emoji = string.Concat(Enumerable.Repeat("😀", 30));
        var cut = StormChunker.Chunk(emoji, "v", new(3, 3, 9, 1));
        var only = Assert.Single(cut);
        Assert.True(only.Truncated);
        Assert.False(char.IsHighSurrogate(only.Text[^2]));
    }
}
