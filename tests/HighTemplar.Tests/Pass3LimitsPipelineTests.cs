using HighTemplar.Engine;
using HighTemplar.ViewModels;
using Xunit;

namespace HighTemplar.Tests;

public class Pass3LimitsPipelineTests
{
    static ModeRequest Req(Rig r, string raw, DictationMode mode) =>
        new(raw, mode, new TargetInfo { AppLabel = "Editor" }, r.Settings.Current, Guid.NewGuid(), Guid.NewGuid());

    static Rig WithCaps(UsageCaps caps, Action<Rig>? more = null) =>
        new([], r => { r.Settings.Current = r.Settings.Current with { Caps = caps }; more?.Invoke(r); });

    static Rig OneUtterance(UsageCaps caps, Action<Rig>? more = null) =>
        new(Rig.OneUtterance(r => { r.Settings.Current = r.Settings.Current with { Caps = caps }; more?.Invoke(r); }));

    static async Task<SessionResult> Run(Rig rig)
    {
        var done = new TaskCompletionSource<SessionResult>();
        rig.Coordinator.SessionEnded += r => done.TrySetResult(r);
        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.Tap)).Ok);
        return await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    static LimitWindowStatus Row(Rig rig, LimitWindowId id) => rig.Meter.Capacity(rig.Settings.Current.Caps).Windows.Single(w => w.Window == id);

    // ---- text rewrite ----

    [Fact]
    public async Task A_full_text_window_skips_the_call_and_returns_the_failed_outcome_with_the_limit_reason()
    {
        var rig = WithCaps(new UsageCaps { TextRequestsPerMinute = 1 });
        var first = await rig.Pipeline.RunAsync(Req(rig, "chat about it", DictationMode.CopilotChat), default);
        Assert.Equal(TransformOutcome.Succeeded, first.Outcome);
        var second = await rig.Pipeline.RunAsync(Req(rig, "chat about it again", DictationMode.CopilotChat), default);
        Assert.Equal((TransformOutcome.Failed, ReasonCode.ProviderLimitReached, ProviderId.None), (second.Outcome, second.Reason, second.By));
        Assert.Null(second.Text);
        Assert.Equal(1, rig.Transform.Calls);
        Assert.Equal(1, rig.Meter.Snapshot(rig.Settings.Current.Caps).TextRequests); // the skipped call is not usage
    }

    [Fact]
    public async Task A_text_slot_that_frees_soon_is_awaited_then_the_call_is_made()
    {
        var rig = WithCaps(new UsageCaps { TextRequestsPerMinute = 1 });
        await rig.Meter.AdmitTextAsync(10, rig.Settings.Current.Caps, default);
        rig.Clock.Advance(TimeSpan.FromSeconds(55));
        var o = await rig.Pipeline.RunAsync(Req(rig, "chat about it", DictationMode.CopilotChat), default);
        Assert.Equal(TransformOutcome.Succeeded, o.Outcome);
        Assert.Equal(1, rig.Transform.Calls);
        Assert.Equal([TimeSpan.FromSeconds(5)], rig.Clock.Delays);
    }

    [Fact]
    public async Task Estimated_tokens_are_counted_in_the_minute_window_when_the_call_is_admitted_not_after()
    {
        var rig = WithCaps(new UsageCaps());
        double seen = -1;
        rig.Transform.Behavior = (raw, _) => { seen = Row(rig, LimitWindowId.TextTokensPerMinute).Used; return Task.FromResult(raw + "."); };
        await rig.Pipeline.RunAsync(Req(rig, "chat about it", DictationMode.CopilotChat), default);
        Assert.True(seen > 0, "the tokens were already in the window while the provider call was running");
        Assert.Equal(seen, Row(rig, LimitWindowId.TextTokensPerMinute).Used);
        Assert.Equal(1, Row(rig, LimitWindowId.TextRequestsPerMinute).Used);
    }

    [Fact]
    public async Task A_call_too_big_for_the_token_window_is_skipped_without_a_provider_call()
    {
        var rig = WithCaps(new UsageCaps { TextTokensPerMinute = 50 });
        var o = await rig.Pipeline.RunAsync(Req(rig, string.Join(' ', Enumerable.Repeat("word", 400)), DictationMode.CopilotChat), default);
        Assert.Equal(ReasonCode.ProviderLimitReached, o.Reason);
        Assert.Equal(0, rig.Transform.Calls);
        Assert.Empty(rig.Clock.Delays);
    }

    [Fact]
    public async Task Rules_only_and_no_call_modes_never_touch_the_text_window()
    {
        var rig = WithCaps(new UsageCaps { TextRequestsPerMinute = 1 });
        await rig.Pipeline.RunAsync(Req(rig, "um ref 12 uh", DictationMode.StrictRecord), default);
        await rig.Pipeline.RunAsync(Req(rig, "x y", DictationMode.Raw), default);
        await rig.Pipeline.RunAsync(Req(rig, "um hello there", DictationMode.Clean), default); // rules are confident, no model
        Assert.Equal(0, Row(rig, LimitWindowId.TextRequestsPerMinute).Used);
    }

    [Fact]
    public async Task A_skipped_rewrite_still_inserts_the_raw_text_under_the_default_preference()
    {
        var rig = OneUtterance(new UsageCaps { TextRequestsPerMinute = 1 }, r => r.Meter.AdmitTextAsync(1, r.Settings.Current.Caps, default).GetAwaiter().GetResult());
        var take = (await Run(rig)).Takes.Single();
        Assert.Equal(TakeOutcome.Inserted, take.Outcome);
        Assert.Equal(0, rig.Transform.Calls);
        Assert.Equal("hello world", rig.Insertion.Inserted.Single().Text);
        var saved = rig.Store.Items.Single();
        Assert.Equal((TransformOutcome.Failed, ReasonCode.ProviderLimitReached), (saved.Transform, saved.TransformReason));
        Assert.Equal("hello world", saved.RawText);
    }

    [Fact]
    public async Task A_skipped_rewrite_holds_the_take_when_the_preference_is_insert_transformed()
    {
        var rig = OneUtterance(new UsageCaps { TextRequestsPerMinute = 1 }, r =>
        {
            r.Settings.Current = r.Settings.Current with { InsertPreference = InsertPreference.InsertTransformed };
            r.Meter.AdmitTextAsync(1, r.Settings.Current.Caps, default).GetAwaiter().GetResult();
        });
        var take = (await Run(rig)).Takes.Single();
        Assert.Equal(TakeOutcome.Held, take.Outcome);
        Assert.Empty(rig.Insertion.Inserted);
        Assert.Equal(0, rig.Transform.Calls);
        Assert.Equal("hello world", rig.Store.Items.Single().RawText);
        Assert.Contains("skipped", TakeNotices.Describe(take));
    }

    // ---- speech ----

    [Fact]
    public async Task An_admitted_speech_call_is_recorded_in_the_minute_and_hour_windows()
    {
        var rig = OneUtterance(new UsageCaps());
        var take = (await Run(rig)).Takes.Single();
        Assert.Equal(TakeOutcome.Inserted, take.Outcome);
        Assert.Equal(1, Row(rig, LimitWindowId.SpeechRequestsPerMinute).Used);
        Assert.True(Row(rig, LimitWindowId.SpeechAudioSecondsPerHour).Used > 0);
        Assert.Equal(1, rig.Stt.Calls);
    }

    [Fact]
    public async Task Each_retry_attempt_is_admitted_so_a_retried_call_uses_two_slots()
    {
        var rig = OneUtterance(new UsageCaps(), r =>
        {
            int n = 0;
            r.Stt.Default = _ => ++n == 1 ? throw ProviderErrors.FromHttpStatus(503) : Task.FromResult("hello world");
        });
        var take = (await Run(rig)).Takes.Single();
        Assert.Equal(TakeOutcome.Inserted, take.Outcome);
        Assert.Equal(2, rig.Stt.Calls);
        Assert.Equal(2, Row(rig, LimitWindowId.SpeechRequestsPerMinute).Used);
    }

    [Fact]
    public async Task A_full_speech_window_with_no_offline_engine_fails_plainly_with_no_provider_call_and_nothing_stored()
    {
        var rig = OneUtterance(new UsageCaps { SpeechRequestsPerMinute = 1 }, r => r.Meter.AdmitSpeechAsync(1, r.Settings.Current.Caps, default).GetAwaiter().GetResult());
        var take = (await Run(rig)).Takes.Single();
        Assert.Equal((TakeOutcome.Failed, ReasonCode.ProviderLimitReached), (take.Outcome, take.Reason));
        Assert.Equal(0, rig.Stt.Calls);
        Assert.Empty(rig.Store.Items);
        Assert.Empty(rig.Insertion.Inserted);
        Assert.Equal(1, Row(rig, LimitWindowId.SpeechRequestsPerMinute).Used); // the denied attempt was not recorded
        Assert.Equal(0, rig.Meter.Snapshot(rig.Settings.Current.Caps).RateLimitHits); // it was not a provider 429
        var notice = TakeNotices.Describe(take);
        Assert.NotNull(notice);
        Assert.DoesNotContain("failed (", notice);
    }

    [Fact]
    public async Task A_full_speech_window_falls_back_to_offline_when_it_is_available_and_offline_never_counts()
    {
        var rig = OneUtterance(new UsageCaps { SpeechRequestsPerMinute = 1 }, r =>
        {
            r.UseOffline = true;
            r.Meter.AdmitSpeechAsync(1, r.Settings.Current.Caps, default).GetAwaiter().GetResult();
        });
        var take = (await Run(rig)).Takes.Single();
        Assert.Equal(TakeOutcome.Inserted, take.Outcome);
        Assert.True(take.UsedOfflineFallback);
        Assert.Equal(0, rig.Stt.Calls);
        Assert.Equal(1, rig.Offline.Calls);
        Assert.Equal(ProviderId.OfflineWhisper, rig.Store.Items.Single().Provider);
        Assert.Equal(1, Row(rig, LimitWindowId.SpeechRequestsPerMinute).Used);
        Assert.Equal(0, rig.Meter.Snapshot(rig.Settings.Current.Caps).SpeechRequests);
    }

    [Fact]
    public async Task A_speech_slot_that_frees_soon_is_awaited_and_the_take_goes_to_the_provider()
    {
        var rig = OneUtterance(new UsageCaps { SpeechRequestsPerMinute = 1 }, r =>
        {
            r.Meter.AdmitSpeechAsync(1, r.Settings.Current.Caps, default).GetAwaiter().GetResult();
            r.Clock.Advance(TimeSpan.FromSeconds(56));
        });
        var take = (await Run(rig)).Takes.Single();
        Assert.Equal(TakeOutcome.Inserted, take.Outcome);
        Assert.Equal(1, rig.Stt.Calls);
        Assert.Contains(TimeSpan.FromSeconds(4), rig.Clock.Delays);
    }

    [Fact]
    public async Task Offline_as_the_chosen_provider_is_never_admitted_against_the_cloud_windows()
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Settings.Current = r.Settings.Current with { Caps = new UsageCaps { SpeechRequestsPerMinute = 1 } }));
        var stt = new Pass2EngineStt(ProviderId.OfflineWhisper);
        var coordinator = new DictationCoordinator(rig.Mic, stt, rig.Pipeline, rig.Store, rig.Targets, rig.Insertion, rig.Settings,
            new DefaultModeResolver(), rig.Diagnostics, rig.Clock, rig.Retry, rig.Meter, null);
        var done = new TaskCompletionSource<SessionResult>();
        coordinator.SessionEnded += r => done.TrySetResult(r);
        Assert.True((await coordinator.StartAsync(RecordingStyle.Tap)).Ok);
        Assert.Equal(TakeOutcome.Inserted, (await done.Task.WaitAsync(TimeSpan.FromSeconds(10))).Takes.Single().Outcome);
        Assert.Equal(0, Row(rig, LimitWindowId.SpeechRequestsPerMinute).Used);
        Assert.Equal(0, Row(rig, LimitWindowId.SpeechAudioSecondsPerHour).Used);
    }

    [Fact]
    public async Task A_real_429_is_still_a_provider_rate_limit_and_is_told_apart_from_the_local_limit()
    {
        var rig = OneUtterance(new UsageCaps(), r => r.Stt.Default = _ => throw ProviderErrors.FromHttpStatus(429));
        var take = (await Run(rig)).Takes.Single();
        Assert.Equal(ReasonCode.ProviderRateLimited, take.Reason);
        Assert.Equal(1, rig.Meter.Snapshot(rig.Settings.Current.Caps).RateLimitHits);
    }

    // ---- messages ----

    [Fact]
    public void The_limit_reason_has_its_own_plain_message_with_no_numbers_names_or_text()
    {
        TakeResult Take(TakeOutcome o, ReasonCode r, Transcript? t = null) =>
            new(Guid.NewGuid(), Guid.NewGuid(), o, r, t, InsertionOutcome.NotAttempted, InsertionStrategy.None, 0, 0);

        var failed = TakeNotices.Describe(Take(TakeOutcome.Failed, ReasonCode.ProviderLimitReached));
        Assert.NotNull(failed);
        Assert.NotEqual(TakeNotices.Describe(Take(TakeOutcome.Failed, ReasonCode.ProviderRateLimited)), failed);
        Assert.DoesNotContain("ProviderLimitReached", failed);
        Assert.DoesNotContain(failed, ch => char.IsDigit(ch));

        var heldRewrite = new Transcript { Id = Guid.NewGuid(), TakeId = Guid.NewGuid(), Captured = DateTimeOffset.UnixEpoch, RawText = "private words",
            Transform = TransformOutcome.Failed, TransformReason = ReasonCode.ProviderLimitReached };
        var held = TakeNotices.Describe(Take(TakeOutcome.Held, ReasonCode.TransformFailed, heldRewrite));
        Assert.Contains("skipped", held);
        Assert.DoesNotContain("private words", held);
        // An ordinary rewrite failure keeps its own message.
        Assert.Contains("rewrite failed", TakeNotices.Describe(Take(TakeOutcome.Held, ReasonCode.TransformFailed, heldRewrite with { TransformReason = ReasonCode.TransformFailed })));
    }
}
