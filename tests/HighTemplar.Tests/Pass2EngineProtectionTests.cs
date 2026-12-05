using System.Text.Json;
using System.Text.Json.Nodes;
using HighTemplar.Application;
using HighTemplar.Engine;
using Xunit;

namespace HighTemplar.Tests;

sealed class Pass2EngineSettingsWriter(StaticSettings settings) : ISettingsWriter
{
    public void SetMode(DictationMode mode) => settings.Current = settings.Current with { Mode = mode };
}

/// <summary>Records when each state is first reached, so a test can await "the take is now in Transforming" without sleeping.</summary>
sealed class Pass2EngineStateLog
{
    readonly Dictionary<DictationState, TaskCompletionSource> reached = [];
    public Pass2EngineStateLog(DictationStateMachine machine)
    {
        foreach (var s in Enum.GetValues<DictationState>()) reached[s] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        reached[machine.State].TrySetResult();
        machine.Changed += c => reached[c.To].TrySetResult();
    }
    public Task Reached(DictationState s) => reached[s].Task.WaitAsync(TimeSpan.FromSeconds(10));
}

/// <summary>The real coordinator, service and surface host adapter over the shared fakes.</summary>
sealed class Pass2EngineHostRig
{
    public Rig Rig { get; }
    public DictationService Service { get; }
    public SurfaceHostAdapter Host { get; }
    public Pass2EngineStateLog States { get; }

    public Pass2EngineHostRig(Rig rig, IEnumerable<Transcript>? seed = null)
    {
        Rig = rig;
        foreach (var t in seed ?? []) rig.Store.Items.Add(t);
        Service = new DictationService(rig.Coordinator, rig.Settings, new Pass2EngineSettingsWriter(rig.Settings));
        States = new Pass2EngineStateLog(rig.Coordinator.Machine);
        Host = new SurfaceHostAdapter(Service, new RecentTranscripts(rig.Store), rig.Store, rig.Meter, rig.Settings, rig.Insertion, rig.Targets, rig.Clock, _ => { }, () => { });
    }

    public static async Task WaitUntil(Func<bool> condition, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("Timed out waiting for: " + what);
            await Task.Delay(10);
        }
    }

    public static Transcript Seed(string raw, TimeSpan before, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(), TakeId = Guid.NewGuid(), Captured = now - before, RawText = raw, Mode = DictationMode.Clean,
        Provider = ProviderId.Groq, TargetApp = "notepad"
    };
}

public class Pass2EngineLiveTests
{
    [Fact]
    public async Task Live_is_true_only_for_the_take_being_rewritten_and_the_new_take_is_shown_from_its_raw_text()
    {
        var sttGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var rewriteGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var rig = new Rig(Rig.OneUtterance(r =>
        {
            r.Stt.Script.Enqueue(_ => sttGate.Task);
            r.Transform.Behavior = (_, _) => rewriteGate.Task;
        }));
        var first = Pass2EngineHostRig.Seed("Earlier finished take.", TimeSpan.FromHours(1), rig.Clock.UtcNow);
        var h = new Pass2EngineHostRig(rig, [first]);
        await Pass2EngineHostRig.WaitUntil(() => h.Host.Active() is not null, "initial take loaded");
        var ended = new TaskCompletionSource<SessionResult>();
        rig.Coordinator.SessionEnded += r => ended.TrySetResult(r);

        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.Tap)).Ok);
        await h.States.Reached(DictationState.Transcribing);
        // While the new take is only being transcribed the previous take stays shown, and it is NOT live.
        Assert.Equal(first.Id, h.Host.Active()!.Ref.TranscriptId);
        Assert.False(h.Host.Active()!.Live);

        sttGate.SetResult("second take");
        await h.States.Reached(DictationState.Transforming);
        // The new take's raw text is already durable: it becomes the shown take, flagged live, and the old one is gone from the lens.
        await Pass2EngineHostRig.WaitUntil(() => h.Host.Active()!.Ref.TranscriptId != first.Id, "new take shown during the rewrite");
        var live = h.Host.Active()!;
        Assert.True(live.Live);
        Assert.Equal("second take", live.Text);
        Assert.Equal(rig.Coordinator.CurrentTakeId, rig.Store.Items.Single(t => t.Id == live.Ref.TranscriptId).TakeId);

        rewriteGate.SetResult("Second take.");
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Pass2EngineHostRig.WaitUntil(() => h.Host.Active()!.Text == "Second take.", "transformed text shown");
        Assert.False(h.Host.Active()!.Live);
    }

    [Fact]
    public async Task A_pinned_older_take_is_never_live_while_the_newest_is_rewritten()
    {
        var rewriteGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var rig = new Rig(Rig.OneUtterance(r => r.Transform.Behavior = (_, _) => rewriteGate.Task));
        var first = Pass2EngineHostRig.Seed("Earlier finished take.", TimeSpan.FromHours(1), rig.Clock.UtcNow);
        var h = new Pass2EngineHostRig(rig, [first]);
        await Pass2EngineHostRig.WaitUntil(() => h.Host.Active() is not null, "initial take loaded");
        await h.Host.HandleIntentAsync("transcript.select", new JsonObject { ["id"] = first.Id.ToString() }, default);
        var ended = new TaskCompletionSource<SessionResult>();
        rig.Coordinator.SessionEnded += r => ended.TrySetResult(r);

        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.Tap)).Ok);
        await h.States.Reached(DictationState.Transforming);
        Assert.Equal(first.Id, h.Host.Active()!.Ref.TranscriptId);
        Assert.False(h.Host.Active()!.Live);
        rewriteGate.SetResult("Second take.");
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Cancelling_during_the_rewrite_leaves_the_raw_text_shown_and_not_live()
    {
        var rewriteGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var rig = new Rig(Rig.OneUtterance(r => r.Transform.Behavior = (_, _) => rewriteGate.Task));
        var h = new Pass2EngineHostRig(rig);
        var ended = new TaskCompletionSource<SessionResult>();
        rig.Coordinator.SessionEnded += r => ended.TrySetResult(r);
        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.Tap)).Ok);
        await h.States.Reached(DictationState.Transforming);
        await Pass2EngineHostRig.WaitUntil(() => h.Host.Active()?.Live == true, "live while rewriting");

        var cancel = rig.Coordinator.CancelAsync();
        rewriteGate.SetCanceled();
        await cancel.WaitAsync(TimeSpan.FromSeconds(10));
        await Pass2EngineHostRig.WaitUntil(() => h.Host.Active()!.Live == false, "live cleared after cancel");
        Assert.Equal("hello world", h.Host.Active()!.Text); // the raw text was already durable
    }

    [Fact]
    public async Task record_toggle_on_a_running_session_answers_at_once_instead_of_waiting_for_the_whole_take()
    {
        var sttGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var rig = new Rig(Rig.OneUtterance(r => r.Stt.Script.Enqueue(_ => sttGate.Task)));
        var h = new Pass2EngineHostRig(rig);
        var ended = new TaskCompletionSource<SessionResult>();
        rig.Coordinator.SessionEnded += r => ended.TrySetResult(r);

        var start = await h.Host.HandleIntentAsync("record.toggle", new JsonObject(), default);
        Assert.True(start!["started"]!.GetValue<bool>());
        await h.States.Reached(DictationState.Transcribing);

        // The take is stuck in transcription. A blocking stop would never answer; this must.
        var stop = await h.Host.HandleIntentAsync("record.toggle", new JsonObject(), default).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(stop!["started"]!.GetValue<bool>());
        Assert.False(ended.Task.IsCompleted);

        sttGate.SetResult("hello there");
        var session = await ended.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(session.Takes);
    }
}

public class Pass2EngineProtectionTests
{
    static Rig Protected(Action<Rig>? more = null) => new(Rig.OneUtterance(r =>
    {
        r.Targets.Captured = r.Targets.Captured with { IsProtectedField = true };
        more?.Invoke(r);
    }));

    static async Task<SessionResult> Run(Rig rig)
    {
        var done = new TaskCompletionSource<SessionResult>();
        rig.Coordinator.SessionEnded += r => done.TrySetResult(r);
        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.Tap)).Ok);
        return await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    static async Task AssertMasked(Rig rig, string secretWord)
    {
        var h = new Pass2EngineHostRig(rig);
        await Pass2EngineHostRig.WaitUntil(() => h.Host.Active() is not null, "take loaded");
        var takes = h.Host.ViewSnapshot("takes")!;
        Assert.DoesNotContain(secretWord, takes.ToJsonString());
        Assert.Equal("•••", takes["takes"]![0]!["preview"]!.GetValue<string>());
        Assert.True(h.Host.Active()!.Protected);
        var ep = new SurfaceEndpoint(h.Host, new UnavailableChunkEditor());
        await ep.HandleAsync(new(1, "req", "h", "hello", false, new JsonObject { ["contract"] = new JsonObject { ["major"] = 1 } }), default);
        var lens = await ep.HandleAsync(new(1, "req", "l", "view.subscribe", false, new JsonObject { ["view"] = "lens" }), default);
        Assert.DoesNotContain(secretWord, lens.Body!.ToJsonString());
    }

    [Fact]
    public async Task The_first_save_of_a_take_dictated_into_a_protected_field_already_carries_the_sticky_mark()
    {
        var rig = Protected(r => r.Store.FailSavesFrom = 2); // every save after the first one fails: the later insertion result is never recorded
        await Run(rig);
        var stored = Assert.Single(rig.Store.Items);
        Assert.True(stored.ProtectedDestination);
        Assert.Null(stored.LastInsertion);
        await AssertMasked(rig, "hello");
    }

    [Fact]
    public async Task Hold_for_review_into_a_protected_field_is_masked()
    {
        var rig = Protected(r => r.Settings.Current = r.Settings.Current with { InsertPreference = InsertPreference.HoldForReview });
        var take = (await Run(rig)).Takes.Single();
        Assert.Equal(ReasonCode.HeldForReview, take.Reason); // the reason code no longer decides whether the take is masked
        Assert.True(rig.Store.Items.Single().ProtectedDestination);
        await AssertMasked(rig, "hello");
    }

    [Fact]
    public async Task Copy_only_into_a_protected_field_puts_nothing_on_the_clipboard_and_is_masked()
    {
        var rig = Protected(r => r.Settings.Current = r.Settings.Current with { InsertPreference = InsertPreference.CopyOnly });
        var take = (await Run(rig)).Takes.Single();
        Assert.Empty(rig.Insertion.Copied);
        Assert.Empty(rig.Insertion.Inserted);
        Assert.Equal(TakeOutcome.Held, take.Outcome);
        Assert.Equal(ReasonCode.TargetProtectedField, take.Reason);
        Assert.Equal(InsertionOutcome.Refused, rig.Store.Items.Single().LastInsertion!.Outcome);
        await AssertMasked(rig, "hello");
    }

    [Fact]
    public async Task A_closed_window_does_not_hide_that_the_destination_was_protected()
    {
        var rig = Protected(r => r.Targets.Observe = c => c with { WindowExists = false });
        var take = (await Run(rig)).Takes.Single();
        Assert.Equal(ReasonCode.TargetProtectedField, take.Reason);
        Assert.Equal(ReasonCode.TargetProtectedField, rig.Store.Items.Single().LastInsertion!.Reason);
        await AssertMasked(rig, "hello");
    }

    [Fact]
    public async Task A_failed_observation_of_a_protected_destination_is_still_protected()
    {
        var rig = Protected(r => r.Targets.Observe = _ => throw new InvalidOperationException("uia gone"));
        var take = (await Run(rig)).Takes.Single();
        Assert.Equal(ReasonCode.TargetProtectedField, take.Reason);
        await AssertMasked(rig, "hello");
    }

    [Fact]
    public void Protection_wins_over_a_closed_window_in_the_evaluator()
    {
        var captured = new TargetInfo { IsProtectedField = true };
        Assert.Equal(ReasonCode.TargetProtectedField, TargetEvaluator.Evaluate(captured, captured with { WindowExists = false }));
        Assert.Equal(ReasonCode.TargetClosed, TargetEvaluator.Evaluate(new TargetInfo(), new TargetInfo { WindowExists = false }));
    }

    [Fact]
    public async Task Words_dictated_into_a_protected_field_are_not_sent_to_a_rewrite_provider()
    {
        var rig = Protected();
        await Run(rig);
        Assert.Equal(0, rig.Transform.Calls);
        var stored = rig.Store.Items.Single();
        Assert.Equal(TransformOutcome.Skipped, stored.Transform);
        Assert.Equal("hello world", stored.RawText);
    }

    [Fact]
    public async Task The_recovery_log_keeps_no_text_for_a_protected_refusal()
    {
        var rig = Protected();
        await Run(rig);
        var t = Assert.Single(rig.TransactionLog.Recent(5));
        Assert.Equal(InsertionOutcome.Refused, t.Outcome);
        Assert.Equal("", t.RecoveryText);
        Assert.Equal("", t.IntendedText);
        var diagnostics = string.Join("\n", rig.Diagnostics.Events.Select(e => JsonSerializer.Serialize(e)));
        Assert.DoesNotContain("hello", diagnostics);
    }

    [Fact]
    public async Task An_unprotected_take_keeps_its_recovery_text_and_is_not_marked()
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Insertion.Result = new(InsertionOutcome.Failed, ReasonCode.InsertionFailed, InsertionStrategy.ClipboardPaste)));
        await Run(rig);
        Assert.Equal("Hello world.", rig.TransactionLog.LatestNeedingRecovery()!.RecoveryText);
        Assert.False(rig.Store.Items.Single().ProtectedDestination);
    }

    [Fact]
    public async Task A_protected_take_cannot_be_inserted_again_elsewhere_and_stays_masked()
    {
        var rig = Protected();
        await Run(rig);
        var h = new Pass2EngineHostRig(rig);
        var take = rig.Store.Items.Single();
        rig.Targets.Captured = new TargetInfo { WindowHandle = 5, ProcessId = 5, AppLabel = "Notepad", Class = TargetClass.PlainEditor }; // an ordinary destination now
        rig.Insertion.Inserted.Clear();
        var result = await h.Host.InsertAsync(take.BestText, take.Id, default);
        Assert.Equal(InsertionOutcome.Refused, result.Outcome);
        Assert.Equal(ReasonCode.TargetProtectedField, result.Reason);
        Assert.Empty(rig.Insertion.Inserted);
        var res = await h.Host.HandleIntentAsync("transcript.insert", new JsonObject { ["id"] = take.Id.ToString() }, default);
        Assert.False(res!["ok"]!.GetValue<bool>());
        Assert.Equal("protected_target", res["reason"]!.GetValue<string>());
        Assert.True(rig.Store.Items.Single().ProtectedDestination);
        await AssertMasked(rig, "hello");
    }

    [Fact]
    public void The_sticky_mark_is_a_backward_compatible_json_addition()
    {
        var old = $$"""{"Id":"{{Guid.NewGuid()}}","TakeId":"{{Guid.NewGuid()}}","Captured":"2026-12-05T12:00:00+00:00","RawText":"synthetic"}""";
        var read = JsonSerializer.Deserialize<Transcript>(old)!;
        Assert.False(read.ProtectedDestination);
        var round = JsonSerializer.Deserialize<Transcript>(JsonSerializer.Serialize(read with { ProtectedDestination = true }))!;
        Assert.True(round.ProtectedDestination);
    }
}
