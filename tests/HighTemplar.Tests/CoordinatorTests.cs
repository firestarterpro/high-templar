using System.Text.Json;
using HighTemplar.Engine;
using Xunit;

namespace HighTemplar.Tests;

public class CoordinatorTests
{
    static async Task<SessionResult> RunTap(Rig rig)
    {
        var start = await rig.Coordinator.StartAsync(RecordingStyle.Tap);
        Assert.True(start.Ok);
        await rig.Mic.AllDelivered.Task;
        return (await rig.Coordinator.StopAsync())!;
    }

    // Tap with silence-stop ends itself after the first pause segment.
    static async Task<SessionResult> RunSilenceStop(Rig rig)
    {
        var done = new TaskCompletionSource<SessionResult>();
        rig.Coordinator.SessionEnded += r => done.TrySetResult(r);
        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.Tap)).Ok);
        return await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Tap_happy_path_walks_every_state_and_inserts_the_transformed_text()
    {
        var rig = new Rig(Rig.OneUtterance());
        var session = await RunSilenceStop(rig);
        var take = Assert.Single(session.Takes);
        Assert.Equal(TakeOutcome.Inserted, take.Outcome);
        Assert.Equal("Hello world.", rig.Insertion.Inserted.Single().Text);
        var t = rig.Store.Items.Single();
        Assert.Equal("hello world", t.RawText);
        Assert.Equal("Hello world.", t.TransformedText);
        Assert.Equal(InsertionOutcome.Confirmed, t.LastInsertion!.Outcome);
        DictationState[] expected = [DictationState.Arming, DictationState.Listening, DictationState.Segmenting, DictationState.Transcribing,
            DictationState.Transforming, DictationState.Inserting, DictationState.Completed];
        Assert.Equal(expected, rig.Coordinator.Machine.History.Select(h => h.To));
        Assert.True(rig.Mic.Disposed);
    }

    [Fact]
    public async Task Raw_text_is_stored_before_the_rewrite_is_attempted()
    {
        var rig = new Rig(Rig.OneUtterance());
        await RunSilenceStop(rig);
        Assert.Equal(1, rig.Transform.StoredWhenCalled);
    }

    [Fact]
    public async Task Failed_rewrite_keeps_raw_and_inserts_raw_under_the_fallback_preference()
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Transform.Behavior = (_, _) => throw ProviderErrors.FromHttpStatus(401)));
        var take = (await RunSilenceStop(rig)).Takes.Single();
        Assert.Equal(TakeOutcome.Inserted, take.Outcome);
        Assert.Equal("hello world", rig.Insertion.Inserted.Single().Text);
        var t = rig.Store.Items.Single();
        Assert.Equal(TransformOutcome.Failed, t.Transform);
        Assert.Equal(ReasonCode.ProviderAuth, t.TransformReason);
        Assert.Equal("hello world", t.RawText);
        Assert.Null(t.TransformedText);
    }

    [Fact]
    public async Task Transformed_only_preference_holds_the_take_when_the_rewrite_fails()
    {
        var rig = new Rig(Rig.OneUtterance(r =>
        {
            r.Transform.Behavior = (_, _) => throw ProviderErrors.Timeout();
            r.Settings.Current = r.Settings.Current with { InsertPreference = InsertPreference.InsertTransformed };
        }));
        var take = (await RunSilenceStop(rig)).Takes.Single();
        Assert.Equal(TakeOutcome.Held, take.Outcome);
        Assert.Equal(ReasonCode.TransformFailed, take.Reason);
        Assert.Empty(rig.Insertion.Inserted);
        Assert.Equal("hello world", rig.Store.Items.Single().RawText);
    }

    [Fact]
    public async Task Hold_for_review_never_inserts()
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Settings.Current = r.Settings.Current with { InsertPreference = InsertPreference.HoldForReview }));
        var take = (await RunSilenceStop(rig)).Takes.Single();
        Assert.Equal(TakeOutcome.Held, take.Outcome);
        Assert.Equal(ReasonCode.HeldForReview, take.Reason);
        Assert.Empty(rig.Insertion.Inserted);
        Assert.Equal(InsertionOutcome.Held, rig.Store.Items.Single().LastInsertion!.Outcome);
    }

    [Fact]
    public async Task Copy_only_preference_copies_and_issues_no_input()
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Settings.Current = r.Settings.Current with { InsertPreference = InsertPreference.CopyOnly }));
        var take = (await RunSilenceStop(rig)).Takes.Single();
        Assert.Equal(TakeOutcome.CopiedOnly, take.Outcome);
        Assert.Equal(["Hello world."], rig.Insertion.Copied);
        Assert.Empty(rig.Insertion.Inserted);
    }

    [Theory]
    [InlineData("", ReasonCode.EmptyTranscript)]
    [InlineData("...", ReasonCode.PunctuationOnly)]
    public async Task Empty_or_punctuation_only_takes_are_never_stored_or_inserted(string text, ReasonCode reason)
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Stt.Default = _ => Task.FromResult(text)));
        var take = (await RunSilenceStop(rig)).Takes.Single();
        Assert.Equal(TakeOutcome.NothingToInsert, take.Outcome);
        Assert.Equal(reason, take.Reason);
        Assert.Empty(rig.Store.Items);
        Assert.Empty(rig.Insertion.Inserted);
        Assert.Equal(0, rig.Transform.Calls);
    }

    [Fact]
    public async Task Too_short_audio_is_not_sent_to_a_provider()
    {
        var rig = new Rig(Audio.Startup().Concat(Audio.Voiced(2)), r => r.Settings.Current = r.Settings.Current with { SilenceStop = false });
        var take = (await RunTap(rig)).Takes.Single();
        Assert.Equal(ReasonCode.AudioTooShort, take.Reason);
        Assert.Equal(0, rig.Stt.Calls);
    }

    [Fact]
    public async Task Storage_failure_stops_before_any_rewrite_or_insertion()
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Store.FailSavesFrom = 1));
        var take = (await RunSilenceStop(rig)).Takes.Single();
        Assert.Equal(TakeOutcome.Failed, take.Outcome);
        Assert.Equal(ReasonCode.PersistenceFailed, take.Reason);
        Assert.Equal(0, rig.Transform.Calls);
        Assert.Empty(rig.Insertion.Inserted);
        Assert.Equal(DictationState.Failed, rig.Coordinator.Machine.State);
    }

    [Fact]
    public async Task Transient_provider_errors_are_retried_and_counted()
    {
        var rig = new Rig(Rig.OneUtterance(r =>
        {
            r.Stt.Script.Enqueue(_ => throw ProviderErrors.FromHttpStatus(503));
            r.Stt.Script.Enqueue(_ => throw ProviderErrors.FromHttpStatus(429));
        }));
        var take = (await RunSilenceStop(rig)).Takes.Single();
        Assert.Equal(TakeOutcome.Inserted, take.Outcome);
        Assert.Equal(2, take.Retries);
    }

    [Fact]
    public async Task Auth_failure_fails_the_take_without_retry_and_stores_nothing()
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Stt.Default = _ => throw ProviderErrors.FromHttpStatus(401)));
        var take = (await RunSilenceStop(rig)).Takes.Single();
        Assert.Equal(ReasonCode.ProviderAuth, take.Reason);
        Assert.Equal(1, rig.Stt.Calls);
        Assert.Empty(rig.Store.Items);
    }

    [Fact]
    public async Task Protected_field_is_refused_and_the_transcript_stays_recoverable()
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Targets.Observe = c => c with { IsProtectedField = true }));
        var take = (await RunSilenceStop(rig)).Takes.Single();
        Assert.Equal(TakeOutcome.Held, take.Outcome);
        Assert.Equal(ReasonCode.TargetProtectedField, take.Reason);
        Assert.Equal(InsertionOutcome.Refused, take.Insertion);
        Assert.Empty(rig.Insertion.Inserted);
        Assert.Empty(rig.Insertion.Copied);
        Assert.Equal("hello world", rig.Store.Items.Single().RawText);
    }

    [Theory]
    [InlineData(ReasonCode.TargetWindowChanged)]
    [InlineData(ReasonCode.TargetControlChanged)]
    [InlineData(ReasonCode.TargetClosed)]
    [InlineData(ReasonCode.HighTemplarTookFocus)]
    [InlineData(ReasonCode.UserSelectedOtherTarget)]
    public async Task Each_target_condition_holds_the_take_with_its_own_reason(ReasonCode reason)
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Targets.Observe = c => reason switch
        {
            ReasonCode.TargetWindowChanged => c with { WindowHandle = 999 },
            ReasonCode.TargetControlChanged => c with { ControlKey = "edit2" },
            ReasonCode.TargetClosed => c with { WindowExists = false },
            ReasonCode.HighTemplarTookFocus => c with { IsHighTemplar = true },
            _ => c with { UserSelectedOther = true }
        }));
        var take = (await RunSilenceStop(rig)).Takes.Single();
        Assert.Equal(reason, take.Reason);
        Assert.Equal(TakeOutcome.Held, take.Outcome);
        Assert.Empty(rig.Insertion.Inserted);
        Assert.Single(rig.Store.Items);
    }

    [Fact]
    public async Task Elevated_target_degrades_to_copy_only_with_the_elevation_reason()
    {
        var rig = new Rig(Rig.OneUtterance(r =>
        {
            r.Targets.Observe = c => c with { IsElevated = true };
            r.Insertion.Result = new(InsertionOutcome.CopiedOnly, ReasonCode.TargetElevated, InsertionStrategy.CopyOnly);
        }));
        var take = (await RunSilenceStop(rig)).Takes.Single();
        Assert.Equal(TakeOutcome.CopiedOnly, take.Outcome);
        Assert.Equal(ReasonCode.TargetElevated, take.Reason);
    }

    [Fact]
    public async Task Queued_input_without_confirmation_is_never_reported_as_success()
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Insertion.Result = new(InsertionOutcome.Unconfirmed, ReasonCode.None, InsertionStrategy.ClipboardPaste)));
        var take = (await RunSilenceStop(rig)).Takes.Single();
        Assert.Equal(TakeOutcome.InsertionUnconfirmed, take.Outcome);
        Assert.Equal(ReasonCode.InsertionUnconfirmed, take.Reason);
        Assert.Equal(InsertionOutcome.Unconfirmed, rig.Store.Items.Single().LastInsertion!.Outcome);
    }

    [Fact]
    public async Task Failed_insertion_leaves_the_transcript_recoverable()
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Insertion.Throws = new InvalidOperationException("boom")));
        var take = (await RunSilenceStop(rig)).Takes.Single();
        Assert.Equal(TakeOutcome.Failed, take.Outcome);
        Assert.Equal(ReasonCode.InsertionFailed, take.Reason);
        var t = rig.Store.Items.Single();
        Assert.Equal("hello world", t.RawText);
        Assert.Equal(InsertionOutcome.Failed, t.LastInsertion!.Outcome);
    }

    [Fact]
    public async Task Cancel_discards_audio_cancels_the_provider_call_and_returns_to_idle()
    {
        var entered = new TaskCompletionSource();
        CancellationToken seen = default;
        var rig = new Rig(Rig.OneUtterance(r => r.Stt.Default = async ct => { seen = ct; entered.SetResult(); await Task.Delay(Timeout.Infinite, ct); return ""; }));
        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.Tap)).Ok);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var result = await rig.Coordinator.CancelAsync();
        Assert.Equal(ReasonCode.Cancelled, result!.EndReason);
        Assert.True(seen.IsCancellationRequested);
        Assert.Equal(DictationState.Idle, rig.Coordinator.Machine.State);
        Assert.Empty(rig.Store.Items);
        Assert.Empty(rig.Insertion.Inserted);
        Assert.False(rig.Coordinator.IsActive);
    }

    [Fact]
    public async Task Manual_tap_stop_flushes_buffered_speech_into_one_take()
    {
        var rig = new Rig(Audio.Startup().Concat(Audio.Voiced(10)), r => r.Settings.Current = r.Settings.Current with { SilenceStop = false });
        var session = await RunTap(rig);
        Assert.Equal(TakeOutcome.Inserted, Assert.Single(session.Takes).Outcome);
    }

    [Fact]
    public async Task Hold_to_talk_keeps_one_take_across_pauses_until_release()
    {
        var frames = Audio.Startup().Concat(Audio.Voiced(5)).Concat(Audio.Quiet(30)).Concat(Audio.Voiced(5));
        var rig = new Rig(frames);
        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.Hold)).Ok);
        await rig.Mic.AllDelivered.Task;
        Assert.Equal(RecordingStyle.Hold, rig.Coordinator.ActiveStyle);
        Assert.Equal(DictationState.Listening, rig.Coordinator.Machine.State);
        var session = (await rig.Coordinator.StopAsync())!;
        Assert.Single(session.Takes);
        Assert.Equal(1, rig.Stt.Calls);
    }

    [Fact]
    public async Task Stopping_without_speech_ends_idle_with_a_no_speech_reason()
    {
        var rig = new Rig(Audio.Startup().Concat(Audio.Quiet(5)));
        var session = await RunTap(rig);
        Assert.Empty(session.Takes);
        Assert.Equal(ReasonCode.NoSpeechDetected, session.EndReason);
        Assert.Equal(DictationState.Idle, rig.Coordinator.Machine.State);
    }

    [Fact]
    public async Task Hands_free_processes_every_utterance_even_when_speech_arrives_during_processing()
    {
        // Utterance 2 is fully captured while utterance 1 is still being transcribed; nothing may be dropped.
        var frames = Rig.OneUtterance().Concat(Audio.Voiced(8)).Concat(Audio.Quiet(20));
        TaskCompletionSource<string>? gate = null;
        var rig = new Rig(frames, r =>
        {
            gate = new TaskCompletionSource<string>();
            r.Stt.Script.Enqueue(_ => gate.Task);
            r.Stt.Script.Enqueue(_ => Task.FromResult("second take"));
        });
        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.HandsFree)).Ok);
        await rig.Mic.AllDelivered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, rig.Stt.Calls); // first still in flight, second queued
        gate!.SetResult("first take");
        var session = (await rig.Coordinator.StopAsync())!;
        Assert.Equal(2, session.Takes.Count);
        Assert.All(session.Takes, t => Assert.Equal(TakeOutcome.Inserted, t.Outcome));
        Assert.Equal(["First take.", "Second take."], rig.Insertion.Inserted.Select(i => i.Text));
        Assert.Equal(2, rig.Store.Items.Count);
    }

    [Fact]
    public async Task Hands_free_idle_stop_actually_ends_an_inactive_session_on_the_injected_clock()
    {
        var frames = Audio.Startup().Concat(Audio.Quiet(700)).ToList();
        Rig? rig = null;
        rig = new Rig(frames, onFrame: r => () => r.Clock.Advance(TimeSpan.FromMilliseconds(100)), endsItself: true);
        var done = new TaskCompletionSource<SessionResult>();
        rig.Coordinator.SessionEnded += r => done.TrySetResult(r);
        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.HandsFree)).Ok);
        var session = await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ReasonCode.IdleStopped, session.EndReason);
        Assert.InRange(rig.Mic.Delivered, 600, 620); // ended at ~60 s of audio time, not after all 70 s
        Assert.False(rig.Coordinator.IsActive);
        Assert.Equal(DictationState.Idle, rig.Coordinator.Machine.State);
    }

    [Fact]
    public async Task A_second_start_is_refused_while_a_session_runs()
    {
        var rig = new Rig(Audio.Startup());
        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.Tap)).Ok);
        var second = await rig.Coordinator.StartAsync(RecordingStyle.Hold);
        Assert.Equal(ReasonCode.AlreadyRunning, second.Reason);
        await rig.Coordinator.StopAsync();
    }

    [Fact]
    public async Task Audio_device_failure_fails_the_start_with_a_reason()
    {
        var rig = new Rig([]);
        rig.Mic.OpenFails = new AudioException(ReasonCode.AudioDeviceUnavailable, "Selected microphone is disconnected.");
        var start = await rig.Coordinator.StartAsync(RecordingStyle.Tap);
        Assert.False(start.Ok);
        Assert.Equal(ReasonCode.AudioDeviceUnavailable, start.Reason);
        Assert.Equal(DictationState.Failed, rig.Coordinator.Machine.State);
        Assert.False(rig.Coordinator.IsActive);
    }

    [Fact]
    public async Task Diagnostics_are_typed_correlated_and_free_of_user_content()
    {
        var rig = new Rig(Rig.OneUtterance(r =>
        {
            r.Stt.Default = _ => Task.FromResult("my secret sentence");
            r.Targets.Captured = r.Targets.Captured with { AppLabel = "Payroll Spreadsheet" };
        }));
        await RunSilenceStop(rig);
        var json = string.Join("\n", rig.Diagnostics.Events.Select(e => JsonSerializer.Serialize(e)));
        Assert.DoesNotContain("secret", json);
        Assert.DoesNotContain("My secret", json);
        Assert.DoesNotContain("Payroll", json);
        Assert.Contains(rig.Diagnostics.Events, e => e.Kind == DiagnosticKind.StateChanged && e.ToState == DictationState.Transcribing);
        Assert.Contains(rig.Diagnostics.Events, e => e.Kind == DiagnosticKind.InsertionResult && e.Insertion == InsertionOutcome.Confirmed && e.Strategy == InsertionStrategy.ClipboardPaste);
        var done = Assert.Single(rig.Diagnostics.Events, e => e.Kind == DiagnosticKind.TakeCompleted);
        Assert.NotNull(done.TakeId);
        Assert.Equal(TargetClass.PlainEditor, done.TargetClass);
    }

    [Fact]
    public void Diagnostic_event_type_has_no_free_text_member()
    {
        foreach (var p in typeof(DiagnosticEvent).GetProperties())
        {
            Assert.NotEqual(typeof(string), p.PropertyType);
            Assert.False(typeof(System.Collections.IEnumerable).IsAssignableFrom(p.PropertyType), p.Name);
            Assert.NotEqual(typeof(object), p.PropertyType);
        }
    }
}
