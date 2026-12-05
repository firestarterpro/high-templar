using HighTemplar.Engine;

namespace HighTemplar.Tests;

public class StateMachineTests
{
    [Fact]
    public void Happy_path_transitions_are_valid()
    {
        var sm = new DictationStateMachine();
        foreach (var s in new[] { DictationState.Arming, DictationState.Listening, DictationState.Segmenting,
            DictationState.Transcribing, DictationState.Transforming, DictationState.Inserting, DictationState.Completed })
            sm.Transition(s);
        Assert.Equal(DictationState.Completed, sm.State);
    }

    [Theory]
    [InlineData(DictationState.Idle, DictationState.Listening)]
    [InlineData(DictationState.Idle, DictationState.Inserting)]
    [InlineData(DictationState.Listening, DictationState.Inserting)]
    [InlineData(DictationState.Transcribing, DictationState.Inserting)]
    [InlineData(DictationState.Inserting, DictationState.Listening)]
    [InlineData(DictationState.Completed, DictationState.Transcribing)]
    public void Invalid_transitions_throw(DictationState from, DictationState to)
    {
        Assert.False(DictationStateMachine.IsValid(from, to));
        var sm = new DictationStateMachine();
        // Walk to 'from' via a valid path.
        var path = new Dictionary<DictationState, DictationState[]>
        {
            [DictationState.Idle] = [],
            [DictationState.Listening] = [DictationState.Arming, DictationState.Listening],
            [DictationState.Transcribing] = [DictationState.Arming, DictationState.Listening, DictationState.Segmenting, DictationState.Transcribing],
            [DictationState.Inserting] = [DictationState.Arming, DictationState.Listening, DictationState.Segmenting, DictationState.Transcribing, DictationState.Transforming, DictationState.Inserting],
            [DictationState.Completed] = [DictationState.Arming, DictationState.Listening, DictationState.Completed],
        };
        foreach (var s in path[from]) sm.Transition(s);
        Assert.Throws<InvalidStateTransitionException>(() => sm.Transition(to));
        Assert.Equal(from, sm.State);
    }

    [Fact]
    public void Reset_returns_any_state_to_idle_and_raises_event()
    {
        var sm = new DictationStateMachine();
        var seen = new List<StateChange>();
        sm.Changed += (_, c) => seen.Add(c);
        sm.Transition(DictationState.Arming);
        sm.Transition(DictationState.Listening);
        sm.Reset();
        Assert.Equal(DictationState.Idle, sm.State);
        Assert.Equal(ReasonCode.Cancelled, seen[^1].Reason);
    }

    [Fact]
    public void Failed_and_completed_can_start_again()
    {
        var sm = new DictationStateMachine();
        sm.Transition(DictationState.Arming);
        sm.Transition(DictationState.Failed, ReasonCode.AudioDeviceUnavailable);
        sm.Transition(DictationState.Arming);
        Assert.Equal(DictationState.Arming, sm.State);
    }
}

public class SegmentationTests
{
    static SegmentationOptions Opts(int exclusion = 0) => new(StartupExclusionMs: exclusion);

    [Fact]
    public void Startup_sound_is_excluded()
    {
        var seg = new Segmenter(Opts(1000), pauseStops: true);
        // 800 ms of "speech" inside the exclusion window, then silence: nothing heard.
        for (int i = 0; i < 8; i++) seg.Feed(new FrameInfo(i * 100, 100, true));
        for (int i = 8; i < 40; i++) Assert.Equal(SegmentKind.None, seg.Feed(new FrameInfo(i * 100, 100, false)).Kind);
        Assert.False(seg.HeardSpeech);
        Assert.Equal(SegmentKind.None, seg.Flush().Kind);
    }

    [Fact]
    public void Pause_after_speech_ends_the_segment_in_handsfree()
    {
        var seg = new Segmenter(Opts(), pauseStops: true);
        for (int i = 0; i < 10; i++) seg.Feed(new FrameInfo(i * 100, 100, true));
        SegmentResult? hit = null;
        for (int i = 10; i < 40 && hit is null; i++)
        {
            var r = seg.Feed(new FrameInfo(i * 100, 100, false));
            if (r.Kind == SegmentKind.Segment) hit = r;
        }
        Assert.NotNull(hit);
        Assert.False(hit!.Forced);
        Assert.Equal(0, hit.StartMs);
        Assert.True(hit.EndMs >= 1000 + 1600);
    }

    [Fact]
    public void Pause_does_not_end_manual_takes()
    {
        var seg = new Segmenter(Opts(), pauseStops: false);
        for (int i = 0; i < 10; i++) seg.Feed(new FrameInfo(i * 100, 100, true));
        for (int i = 10; i < 80; i++) Assert.Equal(SegmentKind.None, seg.Feed(new FrameInfo(i * 100, 100, false)).Kind);
        Assert.Equal(SegmentKind.Segment, seg.Flush().Kind);
    }

    [Fact]
    public void First_word_is_not_clipped_by_preroll_buffer()
    {
        var seg = new Segmenter(Opts(), pauseStops: true);
        for (int i = 0; i < 30; i++) seg.Feed(new FrameInfo(i * 100, 100, false));
        seg.Feed(new FrameInfo(3000, 100, true));
        seg.Feed(new FrameInfo(3100, 100, true));
        seg.Feed(new FrameInfo(3200, 100, true));
        var tail = seg.Flush();
        // Segment starts about OverlapMs before speech, not at 0 and not at the speech start.
        Assert.InRange(tail.StartMs, 2600, 2900);
    }

    [Fact]
    public void Hard_limit_cuts_at_silence_not_mid_word()
    {
        var o = new SegmentationOptions(StartupExclusionMs: 0, HardLimitMs: 10000, PauseMs: 100000);
        var seg = new Segmenter(o, pauseStops: true);
        SegmentResult? hit = null;
        // Speech with a 300 ms gap at 8000 to 8300, then speech continues to the limit.
        for (int i = 0; i < 120 && hit is null; i++)
        {
            bool speech = !(i >= 80 && i < 83);
            var r = seg.Feed(new FrameInfo(i * 100, 100, speech));
            if (r.Kind == SegmentKind.Segment) hit = r;
        }
        Assert.NotNull(hit);
        Assert.False(hit!.Forced);
        Assert.InRange(hit.EndMs, 8000, 8300);
        Assert.True(hit.NextStartMs < hit.EndMs, "next segment must overlap the cut");
    }

    [Fact]
    public void Hard_limit_waits_through_grace_then_forces()
    {
        var o = new SegmentationOptions(StartupExclusionMs: 0, HardLimitMs: 5000, CutGraceMs: 2000, PauseMs: 100000);
        var seg = new Segmenter(o, pauseStops: true);
        SegmentResult? hit = null;
        int fedAtHit = 0;
        for (int i = 0; i < 100 && hit is null; i++)
        {
            var r = seg.Feed(new FrameInfo(i * 100, 100, true)); // continuous speech, no gap
            if (r.Kind == SegmentKind.Segment) { hit = r; fedAtHit = i + 1; }
        }
        Assert.NotNull(hit);
        Assert.True(hit!.Forced);
        Assert.True(fedAtHit * 100 >= 7000);
    }

    [Fact]
    public void FindCut_before_limit_returns_null()
    {
        var frames = Enumerable.Range(0, 20).Select(i => new FrameInfo(i * 100, 100, true)).ToList();
        Assert.Null(Segmentation.FindCut(frames, 0, new SegmentationOptions()));
    }

    [Theory]
    [InlineData(0, 1600)]
    [InlineData(20, 1640)]
    [InlineData(1000, 2400)]
    public void Adaptive_pause_grows_with_noise_and_is_clamped(int noise, int expected) =>
        Assert.Equal(expected, Segmentation.AdaptivePauseMs(new SegmentationOptions(), noise));

    [Fact]
    public void Idle_monitor_uses_injected_clock()
    {
        var clock = new FakeClock();
        var idle = new IdleMonitor(clock, 60000);
        clock.Advance(59000);
        Assert.False(idle.IsIdle);
        idle.NoteActivity();
        clock.Advance(59000);
        Assert.False(idle.IsIdle);
        clock.Advance(1500);
        Assert.True(idle.IsIdle);
    }

    [Fact]
    public void Wav_header_is_valid()
    {
        var wav = Wav.Encode(new byte[3200], 16000);
        Assert.Equal(44 + 3200, wav.Length);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(16000, BitConverter.ToInt32(wav, 24));
    }
}

public class RetryTests
{
    [Fact]
    public async Task Transient_errors_retry_with_backoff_then_succeed()
    {
        var clock = new FakeClock();
        int n = 0;
        var r = await RetryPolicy.ExecuteAsync<string>(_ =>
            ++n < 3 ? throw new ProviderException(ReasonCode.ProviderRateLimited, true) : Task.FromResult("ok"),
            new RetryOptions(3, 100, 2), clock, default);
        Assert.True(r.Ok);
        Assert.Equal(3, r.Attempts);
        Assert.Equal([TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200)], clock.Delays);
    }

    [Fact]
    public async Task Permanent_errors_do_not_retry()
    {
        var clock = new FakeClock();
        int n = 0;
        var r = await RetryPolicy.ExecuteAsync<string>(_ => { n++; throw new ProviderException(ReasonCode.ProviderAuthRejected, false); },
            new RetryOptions(5, 100, 2), clock, default);
        Assert.False(r.Ok);
        Assert.Equal(1, n);
        Assert.Equal(ReasonCode.ProviderAuthRejected, r.Reason);
        Assert.Empty(clock.Delays);
    }

    [Fact]
    public async Task Retries_are_bounded()
    {
        int n = 0;
        var r = await RetryPolicy.ExecuteAsync<string>(_ => { n++; throw new HttpRequestException(); },
            new RetryOptions(3, 1, 1), new FakeClock(), default);
        Assert.False(r.Ok);
        Assert.Equal(3, n);
        Assert.True(r.WasTransient);
        Assert.Equal(ReasonCode.ProviderUnavailable, r.Reason);
    }

    [Fact]
    public async Task Caller_cancellation_propagates()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            RetryPolicy.ExecuteAsync<string>(_ => Task.FromResult("x"), new RetryOptions(), new FakeClock(), cts.Token));
    }

    [Fact]
    public void Unknown_exceptions_are_permanent() =>
        Assert.False(RetryPolicy.Classify(new InvalidOperationException()).Transient);
}

public class CoordinatorTests
{
    [Fact]
    public async Task Tap_session_transcribes_transforms_and_inserts()
    {
        var rig = new Rig();
        var result = await rig.TapAsync();
        Assert.Equal(DictationState.Completed, result.FinalState);
        var t = Assert.Single(result.Transcripts);
        Assert.Equal("hello world", t.RawText);
        Assert.Equal("Clean: hello world", t.TransformedText);
        Assert.Equal(TranscriptStatus.Inserted, t.Status);
        Assert.Equal("Clean: hello world", Assert.Single(rig.Insertion.Requests).Text);
    }

    [Fact]
    public async Task Hold_to_talk_uses_the_same_pipeline()
    {
        var rig = new Rig();
        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.HoldToTalk)).Ok);
        rig.Audio.Push(8, true);
        var result = await rig.Coordinator.StopAsync();
        Assert.Equal(TranscriptStatus.Inserted, Assert.Single(result.Transcripts).Status);
    }

    [Fact]
    public async Task Second_start_while_active_is_rejected()
    {
        var rig = new Rig();
        await rig.Coordinator.StartAsync(RecordingStyle.Tap);
        var again = await rig.Coordinator.StartAsync(RecordingStyle.Tap);
        Assert.Equal(ReasonCode.AlreadyActive, again.Reason);
        await rig.Coordinator.StopAsync();
    }

    [Fact]
    public async Task Raw_is_durable_before_transform_runs()
    {
        var rig = new Rig();
        Transcript? seenInStore = null;
        rig.Transform.OnCall = async _ => seenInStore = (await rig.Store.GetRecentAsync(1, default)).FirstOrDefault();
        await rig.TapAsync();
        Assert.NotNull(seenInStore);
        Assert.Equal("hello world", seenInStore!.RawText);
        Assert.Null(seenInStore.TransformedText);
    }

    [Fact]
    public async Task Transform_failure_falls_back_to_raw_and_keeps_both()
    {
        var rig = new Rig();
        for (int i = 0; i < 3; i++) rig.Transform.Failures.Enqueue(new HttpRequestException());
        var result = await rig.TapAsync();
        var t = Assert.Single(result.Transcripts);
        Assert.Equal("hello world", Assert.Single(rig.Insertion.Requests).Text);
        Assert.Equal("hello world", t.RawText);
        Assert.Null(t.TransformedText);
        Assert.Equal(3, rig.Transform.Calls);
        var stored = await rig.Store.GetAsync(t.Id, default);
        Assert.Equal("hello world", stored!.RawText);
    }

    [Fact]
    public async Task Transform_failure_with_insert_transformed_preference_holds_nothing_lost()
    {
        var rig = new Rig(new DictationOptions { Segmentation = new(StartupExclusionMs: 0), Retry = new(1, 1, 1), InsertPreference = InsertPreference.InsertTransformed });
        rig.Transform.Failures.Enqueue(new ProviderException(ReasonCode.ProviderAuthRejected, false));
        var result = await rig.TapAsync();
        Assert.Equal(DictationState.Failed, result.FinalState);
        Assert.Empty(rig.Insertion.Requests);
        var t = Assert.Single(await rig.Store.GetRecentAsync(3, default));
        Assert.Equal(TranscriptStatus.TransformFailed, t.Status);
        Assert.Equal("hello world", t.RawText);
    }

    [Fact]
    public async Task Hold_for_review_inserts_nothing()
    {
        var rig = new Rig(new DictationOptions { Segmentation = new(StartupExclusionMs: 0), InsertPreference = InsertPreference.HoldForReview });
        var result = await rig.TapAsync();
        Assert.Empty(rig.Insertion.Requests);
        Assert.Equal(TranscriptStatus.HeldForReview, Assert.Single(result.Transcripts).Status);
    }

    [Fact]
    public async Task Copy_only_preference_copies_without_input()
    {
        var rig = new Rig(new DictationOptions { Segmentation = new(StartupExclusionMs: 0), InsertPreference = InsertPreference.CopyOnly });
        var result = await rig.TapAsync();
        Assert.Empty(rig.Insertion.Requests);
        Assert.Equal("Clean: hello world", Assert.Single(rig.Clipboard.Writes));
        Assert.Equal(TranscriptStatus.Copied, Assert.Single(result.Transcripts).Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("...")]
    [InlineData("- , ?!")]
    public async Task Empty_or_punctuation_only_takes_are_never_inserted(string text)
    {
        var rig2 = new Rig();
        rig2.Stt = new FakeStt(_ => text);
        var coordinator = new DictationCoordinator(rig2.Audio, rig2.Targets, rig2.Stt, rig2.Transform, rig2.Store, rig2.Pipeline, rig2.Clipboard, rig2.Settings, rig2.Clock);
        await coordinator.StartAsync(RecordingStyle.Tap);
        rig2.Audio.Push(5, true);
        var result = await coordinator.StopAsync();
        Assert.Empty(rig2.Insertion.Requests);
        Assert.Empty(result.Transcripts);
        Assert.Empty(await rig2.Store.GetRecentAsync(3, default));
        Assert.Equal(ReasonCode.EmptyTake, result.Reason);
        Assert.Equal(0, rig2.Transform.Calls);
    }

    [Fact]
    public async Task Transcription_failure_fails_with_reason()
    {
        var rig = new Rig();
        rig.Stt.Throw = new ProviderException(ReasonCode.ProviderAuthRejected, false);
        var result = await rig.TapAsync();
        Assert.Equal(DictationState.Failed, result.FinalState);
        Assert.Equal(ReasonCode.ProviderAuthRejected, result.Reason);
    }

    [Fact]
    public async Task Audio_device_failure_reports_reason_and_allows_retry()
    {
        var rig = new Rig();
        rig.Audio.FailStart = true;
        var o = await rig.Coordinator.StartAsync(RecordingStyle.Tap);
        Assert.Equal(ReasonCode.AudioDeviceUnavailable, o.Reason);
        Assert.Equal(DictationState.Failed, rig.Coordinator.State);
        rig.Audio.FailStart = false;
        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.Tap)).Ok);
        await rig.Coordinator.StopAsync();
    }

    [Fact]
    public async Task Cancel_returns_to_idle_without_inserting()
    {
        var rig = new Rig();
        await rig.Coordinator.StartAsync(RecordingStyle.Tap);
        rig.Audio.Push(5, true);
        await rig.Coordinator.CancelAsync();
        Assert.Equal(DictationState.Idle, rig.Coordinator.State);
        Assert.Empty(rig.Insertion.Requests);
    }

    [Fact]
    public async Task Handsfree_splits_on_pause_and_stops_on_idle()
    {
        var o = new DictationOptions { Segmentation = new(StartupExclusionMs: 0, IdleStopMs: 5000), Retry = new(1, 1, 1) };
        var rig = new Rig(o);
        rig.Stt = new FakeStt(n => $"take {n}");
        var coordinator = new DictationCoordinator(rig.Audio, rig.Targets, rig.Stt, rig.Transform, rig.Store, rig.Pipeline, rig.Clipboard, rig.Settings, rig.Clock);
        await coordinator.StartAsync(RecordingStyle.HandsFree);
        rig.Audio.Push(10, true);
        rig.Audio.Push(20, false); // 2 s pause ends the first take
        for (int i = 0; i < 500 && rig.Insertion.Requests.Count == 0; i++) await Task.Delay(10);
        Assert.Single(rig.Insertion.Requests);
        rig.Clock.Advance(6000);   // then nothing happens for longer than the idle limit
        rig.Audio.Push(1, false);  // next frame lets the loop observe idleness
        var result = await coordinator.StopAsync();
        Assert.Equal(ReasonCode.IdleTimeout, result.Reason);
        Assert.Equal("take 1", Assert.Single(result.Transcripts).RawText);
        Assert.Single(rig.Insertion.Requests);
    }

    [Fact]
    public async Task Diagnostics_are_recorded_for_state_changes()
    {
        var rig = new Rig();
        await rig.TapAsync();
        var states = rig.Diagnostics.Events.OfType<StateChangedEvent>().Select(e => e.To).ToList();
        Assert.Contains(DictationState.Transcribing, states);
        Assert.Contains(DictationState.Completed, states);
    }
}

public class RecentTranscriptTests
{
    static Transcript T(int minute, string raw) => new(Guid.NewGuid(), new DateTimeOffset(2026, 12, 5, 0, minute, 0, TimeSpan.Zero),
        DictationMode.Clean, raw, null, TranscriptStatus.Transcribed);

    [Fact]
    public async Task Only_last_three_newest_first()
    {
        var rig = new Rig();
        foreach (var t in new[] { T(1, "a"), T(2, "b"), T(3, "c"), T(4, "d"), T(5, "e") }) await rig.Store.SaveAsync(t, default);
        var recent = new RecentTranscripts(rig.Store, rig.Transform, rig.Clock, rig.Settings);
        var list = await recent.GetLastThreeAsync(default);
        Assert.Equal(["e", "d", "c"], list.Select(x => x.RawText));
    }

    [Fact]
    public async Task Select_records_selection_and_unknown_id_is_ignored()
    {
        var rig = new Rig();
        var t = T(1, "a");
        await rig.Store.SaveAsync(t, default);
        var recent = new RecentTranscripts(rig.Store, rig.Transform, rig.Clock, rig.Settings);
        Assert.Null(await recent.SelectAsync(Guid.NewGuid(), default));
        Assert.Null(recent.SelectedId);
        await recent.SelectAsync(t.Id, default);
        Assert.Equal(t.Id, recent.SelectedId);
    }

    [Fact]
    public async Task Change_mode_then_retransform_keeps_raw()
    {
        var rig = new Rig();
        var t = T(1, "um so like fix it");
        await rig.Store.SaveAsync(t, default);
        var recent = new RecentTranscripts(rig.Store, rig.Transform, rig.Clock, rig.Settings);
        var changed = await recent.ChangeModeAsync(t.Id, DictationMode.Formal, default);
        Assert.Equal(DictationMode.Formal, changed!.Mode);
        Assert.Equal(0, rig.Transform.Calls);
        var re = await recent.RetransformAsync(t.Id, null, default);
        Assert.Equal("Clean: um so like fix it", re!.TransformedText);
        Assert.Equal("um so like fix it", re.RawText);
        Assert.Equal(DictationMode.Formal, re.Mode);
        Assert.Equal(TranscriptStatus.Transformed, re.Status);
    }

    [Fact]
    public async Task Failed_retransform_keeps_previous_text_and_raw()
    {
        var rig = new Rig();
        var t = T(1, "raw text") with { TransformedText = "old rewrite", Status = TranscriptStatus.Transformed };
        await rig.Store.SaveAsync(t, default);
        rig.Transform.Failures.Enqueue(new ProviderException(ReasonCode.ProviderAuthRejected, false));
        var recent = new RecentTranscripts(rig.Store, rig.Transform, rig.Clock, rig.Settings);
        var re = await recent.RetransformAsync(t.Id, DictationMode.Coding, default);
        Assert.Equal("old rewrite", re!.TransformedText);
        Assert.Equal("raw text", re.RawText);
        Assert.Equal(TranscriptStatus.TransformFailed, re.Status);
        Assert.Equal(ReasonCode.ProviderAuthRejected, re.Reason);
    }

    [Fact]
    public async Task Retransform_to_raw_clears_rewrite_without_provider_call()
    {
        var rig = new Rig();
        var t = T(1, "raw text") with { TransformedText = "rewrite", Status = TranscriptStatus.Transformed };
        await rig.Store.SaveAsync(t, default);
        var recent = new RecentTranscripts(rig.Store, rig.Transform, rig.Clock, rig.Settings);
        var re = await recent.RetransformAsync(t.Id, DictationMode.Raw, default);
        Assert.Null(re!.TransformedText);
        Assert.Equal(0, rig.Transform.Calls);
    }
}
