using HighTemplar.Engine;
using Xunit;

namespace HighTemplar.Tests;

/// <summary>A transcription provider whose id the test chooses (the shared fake always reports Groq).</summary>
sealed class Pass2EngineStt(ProviderId id) : ITranscriptionProvider
{
    public Func<CancellationToken, Task<string>> Behavior { get; set; } = _ => Task.FromResult("hello world");
    public int Calls { get; private set; }
    public ProviderId Id => id;
    public Task<string> TranscribeAsync(TranscriptionRequest request, CancellationToken ct) { Calls++; return Behavior(ct); }
}

/// <summary>An audio source whose open call waits for the test, optionally ignoring the cancellation token like a driver that cannot be interrupted.</summary>
sealed class Pass2EngineGatedAudio(bool honorsCancellation) : IAudioSource
{
    public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ScriptedAudio Capture { get; } = new([]);
    public int Opens { get; private set; }
    public async Task<IAudioCapture> OpenAsync(string inputDevice, CancellationToken ct)
    {
        Opens++;
        if (honorsCancellation) await Gate.Task.WaitAsync(ct); else await Gate.Task;
        return Capture;
    }
}

public class Pass2EngineCapsTests
{
    static Rig Capped(Action<Rig>? more = null) => new(Rig.OneUtterance(r =>
    {
        r.Settings.Current = r.Settings.Current with { Caps = new UsageCaps { AudioSecondsPerDay = 10 } };
        r.Meter.RecordSpeech(1, 10, false); // today's audio is already at the cap
        more?.Invoke(r);
    }));

    static async Task<SessionResult> Run(Rig rig)
    {
        var done = new TaskCompletionSource<SessionResult>();
        rig.Coordinator.SessionEnded += r => done.TrySetResult(r);
        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.Tap)).Ok);
        return await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    // ---- M3-b ----

    [Fact]
    public async Task At_the_audio_cap_with_no_offline_engine_the_take_fails_with_the_cap_reason_and_no_provider_call()
    {
        var rig = Capped();
        var take = (await Run(rig)).Takes.Single();
        Assert.Equal(TakeOutcome.Failed, take.Outcome);
        Assert.Equal(ReasonCode.DailyCapReached, take.Reason);
        Assert.Equal(0, rig.Stt.Calls);
        Assert.Empty(rig.Store.Items);
        Assert.Empty(rig.Insertion.Inserted);
    }

    [Fact]
    public async Task At_the_audio_cap_an_available_offline_engine_takes_the_take_and_the_cloud_is_not_called()
    {
        var rig = Capped(r => r.UseOffline = true);
        var take = (await Run(rig)).Takes.Single();
        Assert.Equal(0, rig.Stt.Calls);
        Assert.Equal(1, rig.Offline.Calls);
        Assert.True(take.UsedOfflineFallback);
        Assert.Equal("offline words", rig.Store.Items.Single().RawText);
        Assert.Equal(ProviderId.OfflineWhisper, rig.Store.Items.Single().Provider);
        // Offline use does not consume the cloud cap further.
        Assert.Equal(10, rig.Meter.Snapshot(rig.Settings.Current.Caps).AudioSeconds);
    }

    [Fact]
    public async Task Below_the_cap_the_cloud_is_used_as_before()
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Settings.Current = r.Settings.Current with { Caps = new UsageCaps { AudioSecondsPerDay = 1000 } }));
        var take = (await Run(rig)).Takes.Single();
        Assert.Equal(1, rig.Stt.Calls);
        Assert.Equal(TakeOutcome.Inserted, take.Outcome);
    }

    // ---- M3-c ----

    [Fact]
    public async Task Offline_transcription_does_not_consume_the_cloud_audio_cap()
    {
        var rig = new Rig(Rig.OneUtterance(_ => { }));
        var stt = new Pass2EngineStt(ProviderId.OfflineWhisper);
        var coordinator = new DictationCoordinator(rig.Mic, stt, rig.Pipeline, rig.Store, rig.Targets, rig.Insertion, rig.Settings,
            new DefaultModeResolver(), rig.Diagnostics, rig.Clock, rig.Retry, rig.Meter, null);
        var done = new TaskCompletionSource<SessionResult>();
        coordinator.SessionEnded += r => done.TrySetResult(r);
        Assert.True((await coordinator.StartAsync(RecordingStyle.Tap)).Ok);
        var take = (await done.Task.WaitAsync(TimeSpan.FromSeconds(10))).Takes.Single();
        Assert.Equal(TakeOutcome.Inserted, take.Outcome);
        Assert.Equal(1, stt.Calls);
        var u = rig.Meter.Snapshot(rig.Settings.Current.Caps);
        Assert.Equal(0, u.AudioSeconds);
        Assert.Equal(0, u.SpeechRequests);
    }

    [Fact]
    public async Task Failed_cloud_attempts_are_not_counted_as_requests_or_audio_but_the_rate_limit_hit_is()
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Stt.Default = _ => throw ProviderErrors.FromHttpStatus(429)));
        var take = (await Run(rig)).Takes.Single();
        Assert.Equal(ReasonCode.ProviderRateLimited, take.Reason);
        Assert.Equal(3, rig.Stt.Calls);
        var u = rig.Meter.Snapshot(rig.Settings.Current.Caps);
        Assert.Equal(0, u.SpeechRequests);
        Assert.Equal(0, u.AudioSeconds);
        Assert.Equal(1, u.RateLimitHits);
    }

    [Fact]
    public async Task A_retried_success_counts_one_request_and_one_segment_of_audio()
    {
        var clean = new Rig(Rig.OneUtterance(_ => { }));
        await Run(clean);
        var once = clean.Meter.Snapshot(clean.Settings.Current.Caps);

        var retried = new Rig(Rig.OneUtterance(r => r.Stt.Script.Enqueue(_ => throw ProviderErrors.FromHttpStatus(503))));
        await Run(retried);
        var twice = retried.Meter.Snapshot(retried.Settings.Current.Caps);
        Assert.Equal(2, retried.Stt.Calls);
        Assert.Equal(1, twice.SpeechRequests);
        Assert.Equal(once.AudioSeconds, twice.AudioSeconds);
        Assert.True(once.AudioSeconds > 0);
    }

    [Fact]
    public async Task Failed_rewrite_attempts_are_not_counted_as_text_requests_or_tokens()
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Transform.Behavior = (_, _) => throw ProviderErrors.FromHttpStatus(429)));
        await Run(rig);
        var u = rig.Meter.Snapshot(rig.Settings.Current.Caps);
        Assert.Equal(0, u.TextRequests);
        Assert.Equal(0, u.TextTokens);
        Assert.Equal(1, u.RateLimitHits);
    }

    [Fact]
    public async Task A_successful_rewrite_counts_one_text_request()
    {
        var rig = new Rig(Rig.OneUtterance(_ => { }));
        await Run(rig);
        var u = rig.Meter.Snapshot(rig.Settings.Current.Caps);
        Assert.Equal(1, u.TextRequests);
        Assert.True(u.TextTokens > 0);
    }

    // ---- M3-d ----

    [Fact]
    public async Task A_retry_after_longer_than_the_maximum_delay_returns_the_failure_without_retrying()
    {
        var clock = new FakeClock();
        int calls = 0;
        var r = await new RetryPolicy(clock).ExecuteAsync<string>(_ => { calls++; throw ProviderErrors.FromHttpStatus(429, TimeSpan.FromSeconds(45)); }, default);
        Assert.False(r.Ok);
        Assert.Equal(1, calls);
        Assert.Equal(1, r.Attempts);
        Assert.Equal(ReasonCode.ProviderRateLimited, r.Reason);
        Assert.Empty(clock.Delays);
    }

    [Fact]
    public async Task A_short_retry_after_is_still_waited_and_retried()
    {
        var clock = new FakeClock();
        int calls = 0;
        var r = await new RetryPolicy(clock).ExecuteAsync(_ => ++calls == 1 ? throw ProviderErrors.FromHttpStatus(429, TimeSpan.FromSeconds(2)) : Task.FromResult("ok"), default);
        Assert.True(r.Ok);
        Assert.Equal(2, r.Attempts);
        Assert.Equal([TimeSpan.FromSeconds(2)], clock.Delays);
    }

    [Fact]
    public async Task A_long_retry_after_on_speech_falls_back_offline_after_one_cloud_call()
    {
        var rig = new Rig(Rig.OneUtterance(r => { r.UseOffline = true; r.Stt.Default = _ => throw ProviderErrors.FromHttpStatus(429, TimeSpan.FromSeconds(60)); }));
        var take = (await Run(rig)).Takes.Single();
        Assert.Equal(1, rig.Stt.Calls);
        Assert.True(take.UsedOfflineFallback);
        Assert.Empty(rig.Clock.Delays);
    }

    // ---- M3-a: the documented usage view is exactly what the host emits ----

    [Fact]
    public void The_usage_caps_are_the_daily_caps_plus_the_owners_provider_limits_of_2026_12_05()
    {
        // Updated by the owner's 2026-12-05 decision: per-minute and per-hour limits for the calls High Templar itself makes now exist (UsageCaps).
        // The surface-facing UsageSnapshot is unchanged: it still carries daily fractions only.
        var names = typeof(UsageCaps).GetProperties().Select(p => p.Name).ToHashSet();
        Assert.True(names.SetEquals(new[] { "TextTokensPerDay", "TextRequestsPerDay", "AudioSecondsPerDay", "ClipboardTokenCap", "WarnFraction",
            "SpeechRequestsPerMinute", "SpeechRequestsPerDay", "SpeechAudioSecondsPerHour", "TextRequestsPerMinute", "TextTokensPerMinute" }));
        Assert.DoesNotContain(typeof(UsageSnapshot).GetProperties(), p => p.Name.Contains("PerMinute") || p.Name.Contains("PerHour"));
    }
}

public class Pass2EngineLifecycleTests
{
    static DictationCoordinator Coordinator(Rig rig, IAudioSource audio, List<SessionResult>? ended = null)
    {
        var c = new DictationCoordinator(audio, rig.Stt, rig.Pipeline, rig.Store, rig.Targets, rig.Insertion, rig.Settings,
            new DefaultModeResolver(), rig.Diagnostics, rig.Clock, rig.Retry, rig.Meter, null);
        if (ended is not null) c.SessionEnded += r => { lock (ended) ended.Add(r); };
        return c;
    }

    static Rig Quiet() => new(Audio.Startup());

    // ---- M4a ----

    [Fact]
    public async Task Stop_during_arming_cancels_the_start_and_returns_a_real_result()
    {
        var audio = new Pass2EngineGatedAudio(honorsCancellation: true);
        var ended = new List<SessionResult>();
        var c = Coordinator(Quiet(), audio, ended);
        var start = c.StartAsync(RecordingStyle.Tap);
        Assert.Equal(DictationState.Arming, c.Machine.State);
        Assert.True(c.IsActive);

        var result = await c.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.NotNull(result); // the old placeholder returned null here, at once, while the session was still opening
        Assert.Equal(ReasonCode.Cancelled, result!.EndReason);
        Assert.Empty(result.Takes);
        var s = await start.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(s.Ok);
        Assert.Equal(ReasonCode.Cancelled, s.Reason);
        Assert.False(c.IsActive);
        Assert.Equal(DictationState.Idle, c.Machine.State);
        Assert.Single(ended);
    }

    [Fact]
    public async Task Stop_during_an_uninterruptible_open_waits_for_it_and_releases_the_microphone()
    {
        var audio = new Pass2EngineGatedAudio(honorsCancellation: false);
        var c = Coordinator(Quiet(), audio);
        var start = c.StartAsync(RecordingStyle.Tap);
        var stop = c.StopAsync();
        Assert.False(stop.IsCompleted); // the start is still opening: stop must not claim to be finished
        Assert.True(c.IsActive);

        audio.Gate.SetResult();
        var result = await stop.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.NotNull(result);
        Assert.Equal(ReasonCode.Cancelled, result!.EndReason);
        Assert.True(audio.Capture.Disposed); // opened after the stop: released, never listened to
        Assert.False((await start).Ok);
        Assert.False(c.IsActive);
        Assert.Equal(DictationState.Idle, c.Machine.State);
    }

    [Fact]
    public async Task Cancel_during_arming_ends_the_session_cleanly()
    {
        var audio = new Pass2EngineGatedAudio(honorsCancellation: true);
        var ended = new List<SessionResult>();
        var c = Coordinator(Quiet(), audio, ended);
        var start = c.StartAsync(RecordingStyle.HandsFree);
        var result = await c.CancelAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(result);
        Assert.Equal(ReasonCode.Cancelled, result!.EndReason);
        Assert.False((await start).Ok);
        Assert.Equal(DictationState.Idle, c.Machine.State);
        Assert.False(c.IsActive);
        Assert.Single(ended);
    }

    [Fact]
    public async Task A_new_start_right_after_stop_returns_succeeds_instead_of_reporting_already_running()
    {
        var audio = new Pass2EngineGatedAudio(honorsCancellation: true);
        var c = Coordinator(Quiet(), audio);
        var first = c.StartAsync(RecordingStyle.Tap);
        Assert.NotNull(await c.StopAsync().WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False((await first).Ok);

        audio.Gate.SetResult(); // the next open succeeds
        var again = await c.StartAsync(RecordingStyle.Tap);
        Assert.True(again.Ok);
        Assert.NotEqual(ReasonCode.AlreadyRunning, again.Reason);
        Assert.NotNull(await c.StopAsync().WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(c.IsActive);
    }

    [Fact]
    public async Task Stop_and_cancel_with_no_session_still_return_null()
    {
        var c = Coordinator(Quiet(), new Pass2EngineGatedAudio(true));
        Assert.Null(await c.StopAsync());
        Assert.Null(await c.CancelAsync());
    }

    // ---- NEW-2: the end of a session that never listened ----

    [Fact]
    public async Task A_start_that_fails_to_open_the_microphone_still_raises_session_ended_once_with_the_reason_and_no_takes()
    {
        var rig = new Rig([]);
        rig.Mic.OpenFails = new AudioException(ReasonCode.AudioDeviceUnavailable, "Selected microphone is disconnected.");
        var ended = new List<SessionResult>();
        rig.Coordinator.SessionEnded += r => ended.Add(r);
        var start = await rig.Coordinator.StartAsync(RecordingStyle.Tap);
        Assert.False(start.Ok);
        var e = Assert.Single(ended);
        Assert.Equal(ReasonCode.AudioDeviceUnavailable, e.EndReason);
        Assert.Empty(e.Takes);
        Assert.False(rig.Coordinator.IsActive);
        Assert.Equal(DictationState.Failed, rig.Coordinator.Machine.State);
    }

    [Fact]
    public async Task A_throwing_subscriber_cannot_keep_an_aborted_session_alive()
    {
        var rig = new Rig([]);
        rig.Mic.OpenFails = new AudioException(ReasonCode.AudioDeviceUnavailable, "gone");
        rig.Coordinator.SessionEnded += _ => throw new InvalidOperationException("handler bug");
        Assert.False((await rig.Coordinator.StartAsync(RecordingStyle.Tap)).Ok);
        Assert.False(rig.Coordinator.IsActive);
        rig.Mic.OpenFails = null;
        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.Tap)).Ok);
        await rig.Coordinator.StopAsync();
    }

    // ---- M4e ----

    [Fact]
    public void State_history_is_capped_and_keeps_the_newest_entries()
    {
        var m = new DictationStateMachine(new FakeClock());
        for (int i = 0; i < 5000; i++)
        {
            m.Transition(DictationState.Arming);
            m.Transition(DictationState.Listening);
            m.Transition(DictationState.Idle);
        }
        Assert.True(m.History.Count <= 256);
        Assert.Equal(DictationState.Idle, m.History[^1].To);
        Assert.Equal(DictationState.Idle, m.State);
    }
}
