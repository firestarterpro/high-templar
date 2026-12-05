using System.Text.Json;
using System.Text.Json.Nodes;
using HighTemplar.Application;
using HighTemplar.Engine;
using Xunit;

namespace HighTemplar.Tests;

/// <summary>A capture that reports, through a task, the moment it is disposed (so a test never polls or sleeps for it).</summary>
sealed class Pass2bEngineCapture : IAudioCapture
{
    public TaskCompletionSource DisposedSignal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int SampleRate => Audio.Rate;
    public async IAsyncEnumerable<AudioFrame> FramesAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        yield break;
    }
    public ValueTask DisposeAsync() { DisposedSignal.TrySetResult(); return ValueTask.CompletedTask; }
}

/// <summary>
/// An audio source whose opens are scripted one by one: each open waits on its own gate and ignores the cancellation token, like a driver
/// that cannot be interrupted. The captures it hands out are the ones the test holds, so disposal can be observed.
/// </summary>
sealed class Pass2bEngineSequenceAudio : IAudioSource
{
    public sealed record Open(TaskCompletionSource Gate, Pass2bEngineCapture Capture);
    readonly Queue<Open> opens = new();
    public int Opens { get; private set; }
    public Open Script(bool gated)
    {
        var o = new Open(new(TaskCreationOptions.RunContinuationsAsynchronously), new());
        if (!gated) o.Gate.SetResult();
        opens.Enqueue(o);
        return o;
    }
    public async Task<IAudioCapture> OpenAsync(string inputDevice, CancellationToken ct)
    {
        Opens++;
        var o = opens.Dequeue();
        await o.Gate.Task; // deliberately ignores ct
        return o.Capture;
    }
}

public class Pass2bEngineProtectedTakeTests
{
    static TranscriptUseCases Use(Rig rig) =>
        new(new RecentTranscripts(rig.Store), rig.Store, rig.Pipeline, rig.Insertion, rig.Targets, rig.Settings, rig.Clock, rig.Diagnostics);

    static Transcript Take(Func<Transcript, Transcript>? shape = null)
    {
        var t = new Transcript { Id = Guid.NewGuid(), TakeId = Guid.NewGuid(), Captured = new(2026, 12, 5, 11, 0, 0, TimeSpan.Zero), RawText = "synthetic words", Mode = DictationMode.Clean };
        return shape?.Invoke(t) ?? t;
    }

    static readonly InsertionRecord LegacyRefusal = new(InsertionOutcome.Refused, ReasonCode.TargetProtectedField, InsertionStrategy.None, new(2026, 12, 5, 11, 0, 1, TimeSpan.Zero));

    public static TheoryData<string> Shapes => new() { "sticky", "legacy" };

    static Transcript Protected(string shape) => shape == "sticky"
        ? Take(t => t with { ProtectedDestination = true })
        : Take(t => t with { LastInsertion = LegacyRefusal }); // stored before the sticky flag existed

    [Fact]
    public void The_shared_predicate_covers_the_sticky_flag_and_the_legacy_refusal_and_nothing_else()
    {
        Assert.False(Take().IsProtected());
        Assert.True(Take(t => t with { ProtectedDestination = true }).IsProtected());
        Assert.True(Take(t => t with { LastInsertion = LegacyRefusal }).IsProtected());
        Assert.False(Take(t => t with { LastInsertion = LegacyRefusal with { Reason = ReasonCode.TargetClosed } }).IsProtected());
    }

    [Fact]
    public void The_predicate_is_not_written_to_storage_and_old_json_still_reads()
    {
        string json = JsonSerializer.Serialize(Take(t => t with { ProtectedDestination = true }));
        Assert.DoesNotContain("IsProtected", json);
        Assert.True(JsonSerializer.Deserialize<Transcript>(json)!.IsProtected());
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public async Task Insert_last_take_refuses_a_protected_take_and_types_nothing(string shape)
    {
        var rig = new Rig([]);
        var t = Protected(shape);
        await rig.Store.SaveAsync(t, default);
        // The destination now is an ordinary text field: the old guard only looked at this new target and let the words through.
        rig.Targets.Captured = new TargetInfo { WindowHandle = 5, ProcessId = 5, AppLabel = "Notepad", Class = TargetClass.PlainEditor };

        var r = await Use(rig).InsertAsync(t.Id);

        Assert.False(r.Ok);
        Assert.Equal(ReasonCode.TargetProtectedField, r.Reason);
        Assert.Empty(rig.Insertion.Inserted);
        Assert.Equal(t, rig.Store.Items.Single()); // nothing recorded over it either
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public async Task Copy_stays_an_explicit_owner_action_for_a_protected_take(string shape)
    {
        var rig = new Rig([]);
        var t = Protected(shape);
        await rig.Store.SaveAsync(t, default);

        var r = await Use(rig).CopyAsync(t.Id);

        Assert.True(r.Ok);
        Assert.Equal(["synthetic words"], rig.Insertion.Copied);
    }

    [Fact]
    public async Task An_ordinary_take_is_still_inserted_again()
    {
        var rig = new Rig([]);
        var t = Take();
        await rig.Store.SaveAsync(t, default);

        var r = await Use(rig).InsertAsync(t.Id);

        Assert.True(r.Ok);
        Assert.Equal("synthetic words", Assert.Single(rig.Insertion.Inserted).Text);
    }

    [Fact]
    public async Task Retransform_refuses_a_legacy_protected_take_without_calling_the_provider()
    {
        var rig = new Rig([]);
        var t = Protected("legacy");
        await rig.Store.SaveAsync(t, default);

        var r = await Use(rig).RetransformAsync(t.Id, DictationMode.Formal);

        Assert.False(r.Ok);
        Assert.Equal(ReasonCode.TargetProtectedField, r.Reason);
        Assert.Equal(0, rig.Transform.Calls);
    }

    [Fact]
    public async Task The_surface_adapter_and_the_use_cases_agree_on_a_legacy_take()
    {
        var rig = new Rig([]);
        var t = Protected("legacy");
        var h = new Pass2EngineHostRig(rig, [t]);
        await Pass2EngineHostRig.WaitUntil(() => h.Host.Active() is not null, "take loaded");

        Assert.True(h.Host.Active()!.Protected);
        var viaSurface = await h.Host.InsertAsync(t.RawText, t.Id, default);
        var viaUseCases = await Use(rig).InsertAsync(t.Id);

        Assert.Equal(InsertionOutcome.Refused, viaSurface.Outcome);
        Assert.Equal(ReasonCode.TargetProtectedField, viaUseCases.Reason);
        Assert.Empty(rig.Insertion.Inserted);
    }
}

public class Pass2bEngineRedecideProtectionTests
{
    static async Task<SessionResult> RunTap(Rig rig)
    {
        var done = new TaskCompletionSource<SessionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Coordinator.SessionEnded += r => done.TrySetResult(r);
        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.Tap)).Ok);
        return await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    static Rig FocusMovedToPassword(Action<Rig>? more = null) => new(Rig.OneUtterance(r =>
    {
        // Captured at session start in Notepad (unprotected); by the time the words are saved the owner is in a password field.
        r.Targets.Observe = c => c with { IsProtectedField = true };
        more?.Invoke(r);
    }));

    [Fact]
    public async Task A_take_spoken_after_focus_moved_into_a_protected_field_is_marked_at_its_first_save_and_not_rewritten()
    {
        var rig = FocusMovedToPassword(r => r.Store.FailSavesFrom = 2); // only the first save succeeds
        var take = (await RunTap(rig)).Takes.Single();

        var stored = Assert.Single(rig.Store.Items);
        Assert.True(stored.ProtectedDestination);
        Assert.Null(stored.LastInsertion);
        Assert.Equal(0, rig.Transform.Calls);
        Assert.Empty(rig.Insertion.Inserted);
        Assert.Equal(TakeOutcome.Held, take.Outcome);
        Assert.Equal(ReasonCode.TargetProtectedField, take.Reason);
    }

    [Fact]
    public async Task Hold_for_review_after_focus_moved_into_a_protected_field_is_marked()
    {
        var rig = FocusMovedToPassword(r => r.Settings.Current = r.Settings.Current with { InsertPreference = InsertPreference.HoldForReview });
        await RunTap(rig);
        Assert.True(rig.Store.Items.Single().ProtectedDestination);
        Assert.Equal(0, rig.Transform.Calls);
    }

    [Fact]
    public async Task Copy_only_after_focus_moved_into_a_protected_field_copies_nothing()
    {
        var rig = FocusMovedToPassword(r => r.Settings.Current = r.Settings.Current with { InsertPreference = InsertPreference.CopyOnly });
        var take = (await RunTap(rig)).Takes.Single();
        Assert.Empty(rig.Insertion.Copied);
        Assert.Equal(ReasonCode.TargetProtectedField, take.Reason);
        Assert.True(rig.Store.Items.Single().ProtectedDestination);
    }

    [Fact]
    public async Task A_failed_observation_fails_closed_for_the_mask_the_rewrite_and_the_insertion()
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Targets.Observe = _ => throw new InvalidOperationException("uia gone")));
        var take = (await RunTap(rig)).Takes.Single();
        Assert.True(rig.Store.Items.Single().ProtectedDestination);
        Assert.Equal(0, rig.Transform.Calls);
        Assert.Empty(rig.Insertion.Inserted);
        Assert.Equal(ReasonCode.TargetProtectedField, take.Reason);
    }

    [Fact]
    public async Task A_take_protected_when_spoken_is_not_typed_elsewhere_if_the_later_check_sees_an_ordinary_field()
    {
        int observed = 0;
        var rig = new Rig(Rig.OneUtterance(r => r.Targets.Observe = c => ++observed == 1 ? c with { IsProtectedField = true } : c));
        var take = (await RunTap(rig)).Takes.Single();
        Assert.Equal(2, observed); // one extra observation per take, no more
        Assert.Empty(rig.Insertion.Inserted);
        Assert.Equal(ReasonCode.TargetProtectedField, take.Reason);
        Assert.True(rig.Store.Items.Single().ProtectedDestination);
    }

    [Fact]
    public async Task An_ordinary_destination_is_unchanged_one_extra_observation_rewrite_and_insertion()
    {
        int observed = 0;
        var rig = new Rig(Rig.OneUtterance(r => r.Targets.Observe = c => { observed++; return c; }));
        var take = (await RunTap(rig)).Takes.Single();
        Assert.Equal(2, observed);
        Assert.Equal(TakeOutcome.Inserted, take.Outcome);
        Assert.False(rig.Store.Items.Single().ProtectedDestination);
        Assert.Equal(1, rig.Transform.Calls);
        Assert.Single(rig.Insertion.Inserted);
    }

    [Fact]
    public async Task A_closed_destination_is_not_protection_and_still_ends_as_closed()
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Targets.Observe = c => c with { WindowExists = false }));
        var take = (await RunTap(rig)).Takes.Single();
        Assert.Equal(ReasonCode.TargetClosed, take.Reason);
        Assert.False(rig.Store.Items.Single().ProtectedDestination);
    }

    [Fact]
    public async Task In_a_hands_free_session_the_second_take_is_protected_when_focus_moved_between_takes()
    {
        int takesDone = 0;
        var frames = Audio.Startup().Concat(Audio.Voiced(10)).Concat(Audio.Quiet(20)).Concat(Audio.Voiced(10)).Concat(Audio.Quiet(20));
        var rig = new Rig(frames, r => r.Targets.Observe = c => Volatile.Read(ref takesDone) >= 1 ? c with { IsProtectedField = true } : c);
        var secondDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Coordinator.TakeCompleted += _ => { if (Interlocked.Increment(ref takesDone) == 2) secondDone.TrySetResult(); };

        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.HandsFree)).Ok);
        await secondDone.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var result = await rig.Coordinator.StopAsync();

        Assert.Equal(2, result!.Takes.Count);
        var first = rig.Store.Items.Single(t => t.TakeId == result.Takes[0].TakeId);
        var second = rig.Store.Items.Single(t => t.TakeId == result.Takes[1].TakeId);
        Assert.False(first.ProtectedDestination);
        Assert.True(second.ProtectedDestination);
        Assert.Equal(1, rig.Transform.Calls); // only the first take reached the rewrite provider
        Assert.Single(rig.Insertion.Inserted);
    }
}

public class Pass2bEngineCurrentTakeTests
{
    [Fact]
    public async Task The_current_take_is_cleared_when_a_take_finishes_and_between_takes_of_a_session()
    {
        var frames = Audio.Startup().Concat(Audio.Voiced(10)).Concat(Audio.Quiet(20)).Concat(Audio.Voiced(10)).Concat(Audio.Quiet(20));
        var rig = new Rig(frames);
        var seenInHandler = new List<Guid?>();
        int done = 0;
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Coordinator.TakeCompleted += _ => { lock (seenInHandler) seenInHandler.Add(rig.Coordinator.CurrentTakeId); if (Interlocked.Increment(ref done) == 2) second.TrySetResult(); };

        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.HandsFree)).Ok);
        await second.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(rig.Coordinator.CurrentTakeId); // a finished take is not "in progress", for the rest of the session
        await rig.Coordinator.StopAsync();

        Assert.All(seenInHandler, id => Assert.Null(id));
        Assert.Null(rig.Coordinator.CurrentTakeId);
        // Every Listening transition (before the take, and after each finished one) is stamped with no take; processing states carry the take.
        var changes = rig.Diagnostics.Events.Where(e => e.Kind == DiagnosticKind.StateChanged).ToList();
        Assert.All(changes.Where(e => e.ToState == DictationState.Listening), e => Assert.Null(e.TakeId));
        Assert.All(changes.Where(e => e.ToState == DictationState.Transcribing), e => Assert.NotNull(e.TakeId));
    }
}

public class Pass2bEngineToggleTests
{
    [Fact]
    public async Task A_toggle_does_not_stop_a_hold_to_talk_session_and_the_service_start_never_stops_a_session()
    {
        var rig = new Rig(Rig.OneUtterance(_ => { }));
        var h = new Pass2EngineHostRig(rig);
        var ended = new TaskCompletionSource<SessionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Coordinator.SessionEnded += r => ended.TrySetResult(r);
        Assert.True((await h.Service.HoldStartAsync()).Ok);

        var reply = await h.Host.HandleIntentAsync("record.toggle", new JsonObject(), default);
        Assert.False(reply!["started"]!.GetValue<bool>());
        var again = await h.Service.StartAsync();
        Assert.False(again.Ok);
        Assert.Equal(ReasonCode.AlreadyRunning, again.Reason);

        Assert.True(h.Service.IsActive);
        Assert.Equal(RecordingStyle.Hold, h.Service.ActiveStyle);
        await rig.Mic.AllDelivered.Task.WaitAsync(TimeSpan.FromSeconds(10)); // the whole utterance has been heard
        await h.Service.HoldStopAsync(); // release ends it; this is the only stop
        var session = await ended.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(session.Takes);
        Assert.Equal(1, rig.Diagnostics.Events.Count(e => e.Kind == DiagnosticKind.SessionStarted));
    }

    [Fact]
    public async Task A_toggle_on_a_tap_session_stops_it_and_never_starts_another()
    {
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var rig = new Rig(Rig.OneUtterance(r => r.Stt.Script.Enqueue(_ => gate.Task)));
        var h = new Pass2EngineHostRig(rig);
        var ended = new TaskCompletionSource<SessionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Coordinator.SessionEnded += r => ended.TrySetResult(r);
        Assert.True((await h.Host.HandleIntentAsync("record.toggle", new JsonObject(), default))!["started"]!.GetValue<bool>());
        await h.States.Reached(DictationState.Transcribing);

        var stop = await h.Host.HandleIntentAsync("record.toggle", new JsonObject(), default);
        Assert.False(stop!["started"]!.GetValue<bool>());
        gate.SetResult("hello there");
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(h.Service.IsActive);
        Assert.Equal(1, rig.Diagnostics.Events.Count(e => e.Kind == DiagnosticKind.SessionStarted));
    }
}

public class Pass2bEngineStepArithmeticTests
{
    static readonly string Text = string.Join(' ', Enumerable.Range(1, 40).Select(i => $"Sentence number {i} goes here."));

    static LensSession Make()
    {
        var l = new LensSession(new(2, 2, 34, 3), true);
        l.Load(TextRef.For(Guid.NewGuid(), "raw", Text), Text, false);
        return l;
    }

    [Fact]
    public void A_huge_forward_step_lands_on_the_last_chunk_instead_of_wrapping_to_the_first()
    {
        var l = Make();
        l.Step(2);
        Assert.Equal(2, l.Selection!.EndIndex);
        l.Step(int.MaxValue);
        Assert.Equal(l.ChunkCount - 1, l.Selection!.EndIndex);
    }

    [Fact]
    public void A_huge_backward_step_lands_on_the_first_chunk()
    {
        var l = Make();
        l.Step(5);
        l.Step(int.MinValue);
        Assert.Equal(0, l.Selection!.StartIndex);
    }

    [Fact]
    public void A_huge_page_delta_lands_on_the_last_page_and_back_to_the_first()
    {
        var l = Make();
        l.PageBy(3);
        l.PageBy(int.MaxValue);
        Assert.Equal(l.PageCount - 1, l.Page(false, false).PageIndex);
        l.PageBy(int.MinValue);
        Assert.Equal(0, l.Page(false, false).PageIndex);
    }

    [Fact]
    public void A_huge_range_extension_clamps_at_the_last_chunk()
    {
        var l = Make();
        l.Step(2);
        l.ExtendBy(int.MaxValue);
        Assert.Equal(l.ChunkCount - 1, l.Selection!.EndIndex);
        Assert.Equal(2, l.Selection!.StartIndex);
    }

    [Fact]
    public async Task selection_step_with_the_largest_accepted_number_goes_to_the_end_through_the_endpoint()
    {
        var host = new Pass2EngineHost { ActiveFn = () => new SurfaceText(TextRef.For(Guid.NewGuid(), "raw", Text), Text, false, false) };
        var ep = new SurfaceEndpoint(host, new UnavailableChunkEditor());
        await ep.HandleAsync(new(1, "req", "h", "hello", false, new JsonObject { ["contract"] = new JsonObject { ["major"] = 1 } }), default);
        Assert.True((await ep.HandleAsync(new(1, "req", "s1", "selection.step", false, new JsonObject { ["delta"] = 2 }), default)).Body!["ok"]!.GetValue<bool>());
        var big = await ep.HandleAsync(new(1, "req", "s2", "selection.step", false, new JsonObject { ["delta"] = 4000000000d }), default);
        Assert.True(big.Body!["ok"]!.GetValue<bool>());
        Assert.Equal(big.Body["chunkCount"]!.GetValue<int>() - 1, big.Body["endIndex"]!.GetValue<int>());
    }

    [Fact]
    public async Task mode_step_with_a_huge_delta_clamps_to_the_ends_of_the_core_ring()
    {
        var rig = new Rig([]);
        var h = new Pass2EngineHostRig(rig);
        var ring = h.Service.ListModes().Where(m => m.Tier == ModeTier.Core).Select(m => m.Mode).ToList();
        Assert.True(ring.Count >= 3, "the test needs a ring with a middle entry");
        h.Service.SelectMode(ring[1]);

        await h.Host.HandleIntentAsync("mode.step", new JsonObject { ["delta"] = int.MaxValue }, default);
        Assert.Equal(ModeCatalog.Canonical(ring[^1]), ModeCatalog.Canonical(rig.Settings.Current.Mode));

        await h.Host.HandleIntentAsync("mode.step", new JsonObject { ["delta"] = int.MinValue }, default);
        Assert.Equal(ModeCatalog.Canonical(ring[0]), ModeCatalog.Canonical(rig.Settings.Current.Mode));
    }
}

public class Pass2bEngineRetryGiveUpTests
{
    static Task<RetryOutcome<string>> Run(FakeClock clock, TimeSpan retryAfter, RetryOptions? options, out Func<int> calls)
    {
        int n = 0; calls = () => n;
        return new RetryPolicy(clock, options).ExecuteAsync(_ => ++n == 1 ? throw ProviderErrors.FromHttpStatus(429, retryAfter) : Task.FromResult("ok"), default);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(20)]
    public async Task A_retry_after_a_little_over_the_maximum_delay_is_waited_clamped_and_retried(int seconds)
    {
        var clock = new FakeClock();
        var r = await Run(clock, TimeSpan.FromSeconds(seconds), null, out var calls);
        Assert.True(r.Ok);
        Assert.Equal(2, calls());
        Assert.Equal([TimeSpan.FromSeconds(4)], clock.Delays);
    }

    [Theory]
    [InlineData(21)]
    [InlineData(45)]
    public async Task A_retry_after_beyond_the_give_up_threshold_returns_the_failure_at_once(int seconds)
    {
        var clock = new FakeClock();
        var r = await Run(clock, TimeSpan.FromSeconds(seconds), null, out var calls);
        Assert.False(r.Ok);
        Assert.Equal(1, calls());
        Assert.Equal(ReasonCode.ProviderRateLimited, r.Reason);
        Assert.Empty(clock.Delays);
    }

    [Fact]
    public async Task The_give_up_threshold_is_its_own_option_not_the_maximum_delay()
    {
        var clock = new FakeClock();
        var r = await Run(clock, TimeSpan.FromSeconds(6), new RetryOptions { GiveUpAfter = TimeSpan.FromSeconds(5) }, out var calls);
        Assert.False(r.Ok);
        Assert.Equal(1, calls());

        var clock2 = new FakeClock();
        var r2 = await Run(clock2, TimeSpan.FromSeconds(6), new RetryOptions { MaxDelay = TimeSpan.FromSeconds(2), GiveUpAfter = TimeSpan.FromSeconds(10) }, out var calls2);
        Assert.True(r2.Ok);
        Assert.Equal(2, calls2());
        Assert.Equal([TimeSpan.FromSeconds(2)], clock2.Delays);
    }
}

public class Pass2bEngineArmingBudgetTests
{
    static DictationCoordinator Coordinator(IAudioSource audio, List<SessionResult> ended)
    {
        var rig = new Rig(Audio.Startup());
        var c = new DictationCoordinator(audio, rig.Stt, rig.Pipeline, rig.Store, rig.Targets, rig.Insertion, rig.Settings,
            new DefaultModeResolver(), rig.Diagnostics, rig.Clock, rig.Retry, rig.Meter, null) { ArmingStopBudget = TimeSpan.FromMilliseconds(50) };
        c.SessionEnded += r => { lock (ended) ended.Add(r); };
        return c;
    }

    [Fact]
    public async Task The_default_budget_is_about_five_seconds()
    {
        var rig = new Rig(Audio.Startup());
        var c = new DictationCoordinator(new Pass2bEngineSequenceAudio(), rig.Stt, rig.Pipeline, rig.Store, rig.Targets, rig.Insertion, rig.Settings,
            new DefaultModeResolver(), rig.Diagnostics, rig.Clock, rig.Retry, rig.Meter, null);
        Assert.Equal(TimeSpan.FromSeconds(5), c.ArmingStopBudget);
        await Task.CompletedTask;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Stop_or_cancel_during_an_open_that_never_returns_ends_the_session_as_cancelled_and_the_late_capture_is_released(bool stop)
    {
        var audio = new Pass2bEngineSequenceAudio();
        var wedged = audio.Script(gated: true);
        var ended = new List<SessionResult>();
        var c = Coordinator(audio, ended);
        var start = c.StartAsync(RecordingStyle.Tap);
        Assert.Equal(DictationState.Arming, c.Machine.State);

        var result = await (stop ? c.StopAsync() : c.CancelAsync()).WaitAsync(TimeSpan.FromSeconds(10)); // returns although the open never did

        Assert.NotNull(result);
        Assert.Equal(ReasonCode.Cancelled, result!.EndReason);
        Assert.Empty(result.Takes);
        Assert.False(c.IsActive);
        Assert.Equal(DictationState.Idle, c.Machine.State);
        Assert.Single(ended);
        Assert.False(wedged.Capture.DisposedSignal.Task.IsCompleted);

        wedged.Gate.SetResult(); // the driver finally answers
        await wedged.Capture.DisposedSignal.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var late = await start.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(late.Ok);
        Assert.Equal(ReasonCode.Cancelled, late.Reason);
        Assert.Single(ended); // the abandoned start did not end the session a second time
        Assert.Equal(DictationState.Idle, c.Machine.State);
    }

    [Fact]
    public async Task A_new_session_started_after_the_abandoned_one_is_not_disturbed_by_the_late_open()
    {
        var audio = new Pass2bEngineSequenceAudio();
        var wedged = audio.Script(gated: true);
        var healthy = audio.Script(gated: false);
        var ended = new List<SessionResult>();
        var c = Coordinator(audio, ended);
        var first = c.StartAsync(RecordingStyle.Tap);
        Assert.NotNull(await c.StopAsync().WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.True((await c.StartAsync(RecordingStyle.Tap)).Ok);
        Assert.Equal(DictationState.Listening, c.Machine.State);

        wedged.Gate.SetResult();
        await wedged.Capture.DisposedSignal.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False((await first.WaitAsync(TimeSpan.FromSeconds(10))).Ok);

        // The late open neither moved the state machine nor released the live session.
        Assert.Equal(DictationState.Listening, c.Machine.State);
        Assert.True(c.IsActive);
        Assert.False(healthy.Capture.DisposedSignal.Task.IsCompleted);
        Assert.Single(ended);

        Assert.NotNull(await c.StopAsync().WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(healthy.Capture.DisposedSignal.Task.IsCompleted);
        Assert.Equal(2, ended.Count);
    }

    [Fact]
    public async Task A_stop_while_the_session_listens_is_not_cut_short_by_the_arming_budget()
    {
        var audio = new Pass2bEngineSequenceAudio();
        audio.Script(gated: false);
        var ended = new List<SessionResult>();
        var c = Coordinator(audio, ended);
        Assert.True((await c.StartAsync(RecordingStyle.Tap)).Ok);

        var result = await c.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.NotNull(result);
        Assert.Equal(ReasonCode.NoSpeechDetected, result!.EndReason); // ended by its own run (nothing was said), not abandoned as a stuck start
        Assert.Single(ended);
    }
}
