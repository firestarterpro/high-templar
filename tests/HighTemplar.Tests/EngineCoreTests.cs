using System.Net.Http;
using HighTemplar.Engine;
using Xunit;

namespace HighTemplar.Tests;

public class StateMachineTests
{
    static DictationStateMachine Machine() => new(new FakeClock());

    [Fact]
    public void Full_pipeline_path_is_allowed_and_recorded()
    {
        var m = Machine();
        DictationState[] path = [DictationState.Arming, DictationState.Listening, DictationState.Segmenting, DictationState.Transcribing,
            DictationState.Transforming, DictationState.Inserting, DictationState.Completed];
        foreach (var s in path) m.Transition(s);
        Assert.Equal(path, m.History.Select(h => h.To));
        Assert.Equal(DictationState.Completed, m.State);
    }

    [Fact]
    public void Invalid_transition_throws_with_stable_reason_and_leaves_state_unchanged()
    {
        var m = Machine();
        var e = Assert.Throws<InvalidTransitionException>(() => m.Transition(DictationState.Inserting));
        Assert.Equal(ReasonCode.InvalidTransition, e.Reason);
        Assert.Equal(DictationState.Idle, m.State);
        Assert.False(m.TryTransition(DictationState.Listening));
    }

    [Theory]
    [InlineData(DictationState.Arming)]
    [InlineData(DictationState.Listening)]
    [InlineData(DictationState.Segmenting)]
    [InlineData(DictationState.Transcribing)]
    [InlineData(DictationState.Transforming)]
    [InlineData(DictationState.Inserting)]
    public void Cancellation_can_return_to_idle_from_every_active_state(DictationState state)
    {
        Assert.True(DictationStateMachine.IsAllowed(state, DictationState.Idle));
    }

    [Fact]
    public void Failed_and_completed_allow_the_next_session_or_next_segment()
    {
        foreach (var from in new[] { DictationState.Failed, DictationState.Completed })
        {
            Assert.True(DictationStateMachine.IsAllowed(from, DictationState.Arming));
            Assert.True(DictationStateMachine.IsAllowed(from, DictationState.Listening));
            Assert.True(DictationStateMachine.IsAllowed(from, DictationState.Idle));
        }
    }

    [Fact]
    public void Changed_event_fires_with_reason()
    {
        var m = Machine();
        StateChange? seen = null;
        m.Changed += c => seen = c;
        m.Transition(DictationState.Arming);
        m.Transition(DictationState.Failed, ReasonCode.AudioDeviceUnavailable);
        Assert.Equal(ReasonCode.AudioDeviceUnavailable, seen!.Reason);
        Assert.Equal(DictationState.Failed, seen.To);
    }

    [Fact]
    public void ReturnToIdle_is_a_noop_when_idle()
    {
        var m = Machine();
        m.ReturnToIdle();
        Assert.Empty(m.History);
    }
}

public class TextHygieneTests
{
    [Theory]
    [InlineData("")] [InlineData("   ")] [InlineData("...")] [InlineData("?!")] [InlineData(" , ")] [InlineData("—")] [InlineData(null)]
    public void Empty_or_punctuation_only_is_not_insertable(string? text) => Assert.False(TextHygiene.IsInsertable(text));

    [Theory]
    [InlineData("a")] [InlineData("42")] [InlineData("Hi.")]
    public void Real_text_is_insertable(string text) => Assert.True(TextHygiene.IsInsertable(text));

    [Fact]
    public void Reason_codes_distinguish_empty_from_punctuation()
    {
        Assert.Equal(ReasonCode.EmptyTranscript, TextHygiene.Check("  "));
        Assert.Equal(ReasonCode.PunctuationOnly, TextHygiene.Check("..."));
    }
}

public class SegmentationTests
{
    static List<SpeechSegment> Run(SegmenterOptions o, IEnumerable<AudioFrame> frames, bool flush = true)
    {
        var s = new SpeechSegmenter(o);
        var list = new List<SpeechSegment>();
        foreach (var f in frames) if (s.Push(f).Segment is { } seg) list.Add(seg);
        if (flush && s.Flush() is { } tail) list.Add(tail);
        return list;
    }

    [Fact]
    public void Startup_sound_is_excluded_from_speech_detection()
    {
        // Voiced frames inside the first 400 ms (the start cue) must not count as speech.
        var frames = Audio.Voiced(4).Concat(Audio.Quiet(30));
        Assert.Empty(Run(new SegmenterOptions(), frames));
    }

    [Fact]
    public void Pause_after_speech_emits_a_pause_segment()
    {
        var segments = Run(new SegmenterOptions(), Rig.OneUtterance(), flush: false);
        var seg = Assert.Single(segments);
        Assert.Equal(SegmentCause.Pause, seg.Cause);
        Assert.Equal(Audio.VoicedSamples(Audio.Voiced(10)), Audio.VoicedSamples(segments));
        Assert.InRange(seg.DurationMs, 1000, 1400); // speech plus a short tail, not the full 1.6 s pause
    }

    [Fact]
    public void Silence_alone_never_produces_a_segment()
    {
        Assert.Empty(Run(new SegmenterOptions(), Audio.Startup().Concat(Audio.Quiet(400))));
    }

    [Fact]
    public void No_speech_is_dropped_across_two_utterances()
    {
        var frames = Audio.Startup().Concat(Audio.Voiced(10)).Concat(Audio.Quiet(20)).Concat(Audio.Voiced(7)).Concat(Audio.Quiet(20)).ToList();
        var segments = Run(new SegmenterOptions(), frames);
        Assert.Equal(2, segments.Count);
        Assert.Equal(Audio.VoicedSamples(frames), Audio.VoicedSamples(segments));
    }

    [Fact]
    public void Pre_roll_keeps_the_quiet_lead_in_without_counting_as_speech()
    {
        var frames = Audio.Startup().Concat(Audio.Quiet(20)).Concat(Audio.Voiced(5)).ToList();
        var seg = Assert.Single(Run(new SegmenterOptions(), frames));
        Assert.InRange(seg.DurationMs, 500, 1200); // 500 ms speech plus a short lead-in, not 2 s of silence
    }

    [Fact]
    public void Hard_limit_cuts_at_a_quiet_frame_and_loses_no_speech()
    {
        var o = new SegmenterOptions { HardLimitMs = 10000 };
        var frames = Audio.Startup().Concat(Audio.Voiced(95)).Concat(Audio.Quiet(1)).Concat(Audio.Voiced(30)).ToList();
        var segments = Run(o, frames);
        Assert.Equal(SegmentCause.HardLimitAtSilence, segments[0].Cause);
        Assert.Equal(Audio.VoicedSamples(frames), Audio.VoicedSamples(segments));
        // The cut sits on the quiet frame, so the first segment ends in silence rather than mid-word.
        Assert.Equal(10, segments[0].Samples[^1]);
    }

    [Fact]
    public void Hard_limit_without_any_pause_forces_a_cut_with_overlap_after_grace()
    {
        var o = new SegmenterOptions { HardLimitMs = 10000, HardLimitGraceMs = 10000 };
        var frames = Audio.Startup().Concat(Audio.Voiced(230)).ToList();
        var segments = Run(o, frames);
        Assert.Equal(SegmentCause.HardLimitForced, segments[0].Cause);
        Assert.True(segments.Count >= 2);
        Assert.True(Audio.VoicedSamples(segments) >= Audio.VoicedSamples(frames), "overlap may repeat audio but must never drop it");
    }

    [Fact]
    public void Hold_style_does_not_cut_on_pauses()
    {
        var frames = Audio.Startup().Concat(Audio.Voiced(5)).Concat(Audio.Quiet(30)).Concat(Audio.Voiced(5)).ToList();
        var segments = Run(new SegmenterOptions { CutOnPause = false }, frames);
        var seg = Assert.Single(segments);
        Assert.Equal(SegmentCause.Stop, seg.Cause);
    }

    [Fact]
    public void Options_are_clamped_like_the_prototype_settings()
    {
        var n = new SegmenterOptions { PauseMs = 100, HardLimitMs = 999999, Sensitivity = 500 }.Normalized();
        Assert.Equal(800, n.PauseMs);
        Assert.Equal(55000, n.HardLimitMs);
        Assert.Equal(100, n.Sensitivity);
    }

    [Fact]
    public void Higher_sensitivity_lowers_the_voice_threshold()
    {
        Assert.True(new VoiceDetector(100).Threshold < new VoiceDetector(88).Threshold);
        Assert.Equal(260 - 1.7 * 88, new VoiceDetector(88).Threshold, 3);
    }

    [Fact]
    public void Idle_monitor_expires_exactly_at_the_limit_on_an_injected_clock()
    {
        var clock = new FakeClock();
        var idle = new IdleMonitor(clock, 60000);
        clock.Advance(TimeSpan.FromMilliseconds(59900));
        Assert.False(idle.IsExpired);
        clock.Advance(TimeSpan.FromMilliseconds(100));
        Assert.True(idle.IsExpired);
        idle.NoteSpeech();
        Assert.False(idle.IsExpired);
    }

    [Fact]
    public void Wav_header_and_downsample()
    {
        var wav = Wav.Encode(new short[1600], 48000);
        Assert.Equal(44 + 3200, wav.Length);
        Assert.Equal(48000, Wav.SampleRate(wav));
        var down = Wav.At16Khz(wav);
        Assert.Equal(16000, Wav.SampleRate(down));
        Assert.Equal(44 + 2 * 533, down.Length);
        var same = Wav.Encode(new short[10], 16000);
        Assert.Same(same, Wav.At16Khz(same));
    }
}

public class RetryTests
{
    static ProviderException Transient() => ProviderErrors.FromHttpStatus(503);

    [Fact]
    public async Task Transient_failures_are_retried_with_backoff_until_success()
    {
        var clock = new FakeClock();
        int calls = 0;
        var r = await new RetryPolicy(clock).ExecuteAsync(_ => ++calls < 3 ? throw Transient() : Task.FromResult("ok"), default);
        Assert.True(r.Ok);
        Assert.Equal(3, r.Attempts);
        Assert.Equal(2, r.Retries);
        Assert.Equal([TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(800)], clock.Delays);
    }

    [Theory]
    [InlineData(401)] [InlineData(403)] [InlineData(400)] [InlineData(404)]
    public async Task Non_transient_failures_are_not_retried(int status)
    {
        int calls = 0;
        var r = await new RetryPolicy(new FakeClock()).ExecuteAsync<string>(_ => { calls++; throw ProviderErrors.FromHttpStatus(status); }, default);
        Assert.False(r.Ok);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Retries_are_bounded_and_report_the_last_reason()
    {
        int calls = 0;
        var r = await new RetryPolicy(new FakeClock()).ExecuteAsync<string>(_ => { calls++; throw ProviderErrors.FromHttpStatus(429); }, default);
        Assert.Equal(3, calls);
        Assert.Equal(ReasonCode.ProviderRateLimited, r.Reason);
        Assert.Equal(3, r.Attempts);
    }

    [Fact]
    public async Task Retry_after_is_honored_up_to_the_cap()
    {
        var clock = new FakeClock();
        int calls = 0;
        await new RetryPolicy(clock, new RetryOptions { MaxAttempts = 3 }).ExecuteAsync<string>(
            _ => ++calls == 1 ? throw ProviderErrors.FromHttpStatus(429, TimeSpan.FromSeconds(2)) : calls == 2 ? throw ProviderErrors.FromHttpStatus(429, TimeSpan.FromSeconds(4)) : Task.FromResult("ok"), default);
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], clock.Delays);
    }

    [Theory]
    [InlineData(401, ReasonCode.ProviderAuth, false)]
    [InlineData(429, ReasonCode.ProviderRateLimited, true)]
    [InlineData(500, ReasonCode.ProviderUnavailable, true)]
    [InlineData(503, ReasonCode.ProviderUnavailable, true)]
    [InlineData(504, ReasonCode.ProviderTimeout, true)]
    [InlineData(422, ReasonCode.ProviderBadResponse, false)]
    public void Http_statuses_are_classified(int status, ReasonCode reason, bool transient)
    {
        var e = ProviderErrors.FromHttpStatus(status);
        Assert.Equal(reason, e.Reason);
        Assert.Equal(transient, e.Transient);
    }

    [Fact]
    public async Task Network_errors_and_timeouts_are_transient()
    {
        var r1 = await new RetryPolicy(new FakeClock()).ExecuteAsync<string>(_ => throw new HttpRequestException("down"), default);
        Assert.Equal(ReasonCode.ProviderNetwork, r1.Reason);
        Assert.Equal(3, r1.Attempts);
        var r2 = await new RetryPolicy(new FakeClock()).ExecuteAsync<string>(_ => throw new TaskCanceledException(), default);
        Assert.Equal(ReasonCode.ProviderTimeout, r2.Reason);
    }

    [Fact]
    public async Task User_cancellation_is_never_swallowed()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new RetryPolicy(new FakeClock()).ExecuteAsync<string>(_ => Task.FromResult("x"), cts.Token));
    }
}

public class PaymentRequiredTests
{
    [Fact]
    public void Http_402_is_never_retried_and_429_is_retryable()
    {
        Assert.False(ProviderErrors.FromHttpStatus(402).Transient);
        Assert.Equal(ReasonCode.ProviderRateLimited, ProviderErrors.FromHttpStatus(402).Reason);
        Assert.True(ProviderErrors.FromHttpStatus(429).Transient);
    }
}
