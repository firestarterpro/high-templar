using System.Text.Json.Nodes;
using HighTemplar.Engine;
using HighTemplar.Persistence;
using Xunit;

namespace HighTemplar.Tests;

/// <summary>A clock whose delay cancels the caller's token, like a user cancelling while a take waits for a provider slot.</summary>
sealed class Pass3LimitsCancellingClock(CancellationTokenSource cts) : IClock
{
    public DateTimeOffset UtcNow { get; } = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    public int Delays { get; private set; }
    public Task Delay(TimeSpan delay, CancellationToken ct) { Delays++; cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; }
}

public class Pass3LimitsMeterTests
{
    static (FakeClock Clock, UsageMeter Meter) NewMeter() { var c = new FakeClock(); return (c, new UsageMeter(c)); }

    static LimitWindowStatus Row(UsageMeter m, UsageCaps caps, LimitWindowId id) => m.Capacity(caps).Windows.Single(w => w.Window == id);

    [Fact]
    public void Defaults_are_the_owners_groq_free_plan_values()
    {
        var c = new UsageCaps();
        Assert.Equal((20, 2_000, 7_200, 28_800), (c.SpeechRequestsPerMinute, c.SpeechRequestsPerDay, c.SpeechAudioSecondsPerHour, c.AudioSecondsPerDay));
        Assert.Equal((30, 1_000, 8_000, 200_000), (c.TextRequestsPerMinute, c.TextRequestsPerDay, c.TextTokensPerMinute, c.TextTokensPerDay));
        Assert.Equal(1_500, c.ClipboardTokenCap);
        Assert.Equal(0.8, c.WarnFraction);
    }

    [Fact]
    public void A_settings_file_saved_before_the_new_fields_loads_with_their_defaults_and_keeps_the_old_values()
    {
        using var dir = new TempDir();
        var protector = new XorProtector();
        var file = new ProtectedFile(dir.File("settings.dat"), protector);
        new ProtectedSettingsStore(file).Update(p => p with { Caps = new UsageCaps { TextTokensPerDay = 123_456, AudioSecondsPerDay = 777 } });

        // Strip the five new fields from the stored JSON, as an older build would have written it.
        var node = JsonNode.Parse(protector.Unprotect(File.ReadAllBytes(file.Path)))!.AsObject();
        var caps = node.Single(kv => kv.Key.Equals("caps", StringComparison.OrdinalIgnoreCase)).Value!.AsObject();
        foreach (var name in new[] { "speechRequestsPerMinute", "speechRequestsPerDay", "speechAudioSecondsPerHour", "textRequestsPerMinute", "textTokensPerMinute" })
            Assert.True(caps.Remove(caps.Single(kv => kv.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Key));
        File.WriteAllBytes(file.Path, protector.Protect(System.Text.Encoding.UTF8.GetBytes(node.ToJsonString())));

        var loaded = new ProtectedSettingsStore(new ProtectedFile(file.Path, protector)).Persisted.Caps;
        Assert.Equal(123_456, loaded.TextTokensPerDay);
        Assert.Equal(777, loaded.AudioSecondsPerDay);
        Assert.Equal((20, 2_000, 7_200, 30, 8_000), (loaded.SpeechRequestsPerMinute, loaded.SpeechRequestsPerDay, loaded.SpeechAudioSecondsPerHour, loaded.TextRequestsPerMinute, loaded.TextTokensPerMinute));
    }

    [Fact]
    public void New_limit_values_round_trip_through_the_settings_file()
    {
        using var dir = new TempDir();
        var file = new ProtectedFile(dir.File("settings.dat"), new XorProtector());
        new ProtectedSettingsStore(file).Update(p => p with { Caps = new UsageCaps { SpeechRequestsPerMinute = 5, TextTokensPerMinute = 4_000 } });
        var loaded = new ProtectedSettingsStore(new ProtectedFile(file.Path, new XorProtector())).Persisted.Caps;
        Assert.Equal((5, 4_000), (loaded.SpeechRequestsPerMinute, loaded.TextTokensPerMinute));
    }

    [Fact]
    public async Task The_twenty_first_speech_request_in_a_minute_is_denied_before_any_call_and_names_the_window()
    {
        var (clock, meter) = NewMeter();
        var caps = new UsageCaps();
        for (int i = 0; i < 20; i++) Assert.True((await meter.AdmitSpeechAsync(1, caps, default)).Admitted);
        var denied = await meter.AdmitSpeechAsync(1, caps, default);
        Assert.False(denied.Admitted);
        Assert.Equal(LimitWindowId.SpeechRequestsPerMinute, denied.Blocking);
        Assert.Equal(TimeSpan.FromSeconds(60), denied.RetryAfter);
        Assert.Empty(clock.Delays);
        Assert.Equal(20, Row(meter, caps, LimitWindowId.SpeechRequestsPerMinute).Used); // the denied call was not recorded
    }

    [Fact]
    public async Task A_slot_that_frees_within_the_bound_is_awaited_through_the_clock_and_then_admitted()
    {
        var (clock, meter) = NewMeter();
        var caps = new UsageCaps { SpeechRequestsPerMinute = 2 };
        await meter.AdmitSpeechAsync(1, caps, default);
        clock.Advance(TimeSpan.FromSeconds(55));
        await meter.AdmitSpeechAsync(1, caps, default);
        var third = await meter.AdmitSpeechAsync(1, caps, default);
        Assert.True(third.Admitted);
        Assert.Equal([TimeSpan.FromSeconds(5)], clock.Delays);
        Assert.Equal(2, Row(meter, caps, LimitWindowId.SpeechRequestsPerMinute).Used); // the first request slid out
    }

    [Fact]
    public async Task A_slot_just_beyond_the_bound_is_not_awaited()
    {
        var (clock, meter) = NewMeter();
        var caps = new UsageCaps { SpeechRequestsPerMinute = 1 };
        await meter.AdmitSpeechAsync(1, caps, default);
        clock.Advance(TimeSpan.FromSeconds(51)); // 9 seconds left, bound is 8
        var denied = await meter.AdmitSpeechAsync(1, caps, default);
        Assert.False(denied.Admitted);
        Assert.Equal(TimeSpan.FromSeconds(9), denied.RetryAfter);
        Assert.Empty(clock.Delays);
        clock.Advance(TimeSpan.FromSeconds(1)); // now 8 seconds left: awaited
        Assert.True((await meter.AdmitSpeechAsync(1, caps, default)).Admitted);
        Assert.Equal([TimeSpan.FromSeconds(8)], clock.Delays);
    }

    [Fact]
    public async Task The_wait_bound_is_adjustable_and_zero_means_never_wait()
    {
        var clock = new FakeClock();
        var meter = new UsageMeter(clock) { MaxAdmissionWait = TimeSpan.Zero };
        var caps = new UsageCaps { SpeechRequestsPerMinute = 1 };
        await meter.AdmitSpeechAsync(1, caps, default);
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.False((await meter.AdmitSpeechAsync(1, caps, default)).Admitted);
        Assert.Empty(clock.Delays);
    }

    [Fact]
    public async Task The_window_slides_so_requests_expire_a_minute_after_they_were_admitted()
    {
        var (clock, meter) = NewMeter();
        var caps = new UsageCaps { SpeechRequestsPerMinute = 3 };
        for (int i = 0; i < 3; i++) { await meter.AdmitSpeechAsync(1, caps, default); clock.Advance(TimeSpan.FromSeconds(10)); }
        Assert.Equal(3, Row(meter, caps, LimitWindowId.SpeechRequestsPerMinute).Used);
        clock.Advance(TimeSpan.FromSeconds(30)); // 60 s after the first, 40 s after the second
        Assert.Equal(2, Row(meter, caps, LimitWindowId.SpeechRequestsPerMinute).Used);
        clock.Advance(TimeSpan.FromSeconds(40));
        Assert.Equal(0, Row(meter, caps, LimitWindowId.SpeechRequestsPerMinute).Used);
    }

    [Fact]
    public async Task Cancelling_a_wait_throws_and_records_nothing()
    {
        using var cts = new CancellationTokenSource();
        var clock = new Pass3LimitsCancellingClock(cts);
        var meter = new UsageMeter(clock) { MaxAdmissionWait = TimeSpan.FromMinutes(5) }; // long enough that the full window is awaited
        var caps = new UsageCaps { SpeechRequestsPerMinute = 1 };
        Assert.True((await meter.AdmitSpeechAsync(1, caps, default)).Admitted);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => meter.AdmitSpeechAsync(1, caps, cts.Token));
        Assert.Equal(1, clock.Delays);
        Assert.Equal(1, Row(meter, caps, LimitWindowId.SpeechRequestsPerMinute).Used);
    }

    [Fact]
    public async Task A_token_already_cancelled_admits_nothing()
    {
        var (_, meter) = NewMeter();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => meter.AdmitTextAsync(10, new UsageCaps(), cts.Token));
        Assert.Equal(0, Row(meter, new UsageCaps(), LimitWindowId.TextRequestsPerMinute).Used);
    }

    [Fact]
    public async Task Audio_seconds_are_limited_per_rolling_hour()
    {
        var (clock, meter) = NewMeter();
        var caps = new UsageCaps();
        Assert.True((await meter.AdmitSpeechAsync(7_000, caps, default)).Admitted);
        var denied = await meter.AdmitSpeechAsync(300, caps, default);
        Assert.False(denied.Admitted);
        Assert.Equal(LimitWindowId.SpeechAudioSecondsPerHour, denied.Blocking);
        Assert.Equal(TimeSpan.FromHours(1), denied.RetryAfter);
        Assert.True((await meter.AdmitSpeechAsync(200, caps, default)).Admitted);
        clock.Advance(TimeSpan.FromHours(1));
        Assert.True((await meter.AdmitSpeechAsync(300, caps, default)).Admitted);
        Assert.Equal(300, Row(meter, caps, LimitWindowId.SpeechAudioSecondsPerHour).Used);
    }

    [Fact]
    public async Task Speech_requests_per_day_are_limited_and_the_persisted_count_survives_a_restart()
    {
        var (clock, meter) = NewMeter();
        var caps = new UsageCaps { SpeechRequestsPerDay = 2, SpeechRequestsPerMinute = 0 };
        Assert.True((await meter.AdmitSpeechAsync(1, caps, default)).Admitted);
        Assert.True((await meter.AdmitSpeechAsync(1, caps, default)).Admitted);
        var denied = await meter.AdmitSpeechAsync(1, caps, default);
        Assert.False(denied.Admitted);
        Assert.Equal(LimitWindowId.SpeechRequestsPerDay, denied.Blocking);
        Assert.Equal(TimeSpan.FromHours(12), denied.RetryAfter); // clock is 12:00 UTC

        var restarted = new UsageMeter(clock);
        restarted.Load([new UsageDay(DateOnly.FromDateTime(clock.UtcNow.UtcDateTime), 2, 0, 0, 0, 0, 0)]);
        Assert.False((await restarted.AdmitSpeechAsync(1, caps, default)).Admitted);

        clock.Advance(TimeSpan.FromHours(12)); // a new UTC day
        Assert.True((await restarted.AdmitSpeechAsync(1, caps, default)).Admitted);
    }

    [Fact]
    public async Task Text_requests_and_estimated_tokens_are_limited_per_minute_and_counted_when_admitted()
    {
        var (clock, meter) = NewMeter();
        var caps = new UsageCaps();
        Assert.True((await meter.AdmitTextAsync(5_000, caps, default)).Admitted);
        Assert.Equal(5_000, Row(meter, caps, LimitWindowId.TextTokensPerMinute).Used);
        var denied = await meter.AdmitTextAsync(4_000, caps, default);
        Assert.False(denied.Admitted);
        Assert.Equal(LimitWindowId.TextTokensPerMinute, denied.Blocking);
        Assert.Equal(5_000, Row(meter, caps, LimitWindowId.TextTokensPerMinute).Used);
        Assert.Equal(1, Row(meter, caps, LimitWindowId.TextRequestsPerMinute).Used);
        Assert.True((await meter.AdmitTextAsync(3_000, caps, default)).Admitted);
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(0, Row(meter, caps, LimitWindowId.TextTokensPerMinute).Used);
    }

    [Fact]
    public async Task A_single_call_larger_than_the_whole_window_is_denied_without_waiting()
    {
        var (clock, meter) = NewMeter();
        var denied = await meter.AdmitTextAsync(9_000, new UsageCaps(), default);
        Assert.False(denied.Admitted);
        Assert.Equal(TimeSpan.MaxValue, denied.RetryAfter);
        Assert.Empty(clock.Delays);
    }

    [Fact]
    public async Task Text_requests_per_minute_deny_the_thirty_first()
    {
        var (_, meter) = NewMeter();
        var caps = new UsageCaps();
        for (int i = 0; i < 30; i++) Assert.True((await meter.AdmitTextAsync(10, caps, default)).Admitted);
        var denied = await meter.AdmitTextAsync(10, caps, default);
        Assert.False(denied.Admitted);
        Assert.Equal(LimitWindowId.TextRequestsPerMinute, denied.Blocking);
    }

    [Fact]
    public async Task A_limit_of_zero_switches_that_limit_off()
    {
        var (_, meter) = NewMeter();
        var caps = new UsageCaps { SpeechRequestsPerMinute = 0, SpeechAudioSecondsPerHour = 0, SpeechRequestsPerDay = 0, TextRequestsPerMinute = -1, TextTokensPerMinute = 0 };
        for (int i = 0; i < 50; i++)
        {
            Assert.True((await meter.AdmitSpeechAsync(500, caps, default)).Admitted);
            Assert.True((await meter.AdmitTextAsync(9_999, caps, default)).Admitted);
        }
        Assert.All(meter.Capacity(caps).Windows.Where(w => w.Limit == 0), w => Assert.Equal(0, w.SecondsUntilFree));
    }

    [Fact]
    public async Task Concurrent_callers_never_exceed_the_limit()
    {
        var clock = new FakeClock();
        var meter = new UsageMeter(clock) { MaxAdmissionWait = TimeSpan.Zero };
        var caps = new UsageCaps();
        var results = await Task.WhenAll(Enumerable.Range(0, 60).Select(_ => Task.Run(() => meter.AdmitSpeechAsync(1, caps, default))));
        Assert.Equal(20, results.Count(r => r.Admitted));
    }

    [Fact]
    public async Task A_clock_that_went_backwards_never_blocks_for_longer_than_one_window()
    {
        var (clock, meter) = NewMeter();
        var caps = new UsageCaps { SpeechRequestsPerMinute = 1 };
        await meter.AdmitSpeechAsync(1, caps, default);
        clock.Advance(TimeSpan.FromHours(-5));
        var denied = await meter.AdmitSpeechAsync(1, caps, default);
        Assert.False(denied.Admitted);
        Assert.True(denied.RetryAfter <= TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Capacity_reports_used_limit_and_seconds_until_a_slot_frees_for_every_window()
    {
        var (clock, meter) = NewMeter();
        var caps = new UsageCaps { SpeechRequestsPerMinute = 2 };
        await meter.AdmitSpeechAsync(30, caps, default);
        clock.Advance(TimeSpan.FromSeconds(20));
        await meter.AdmitSpeechAsync(30, caps, default);
        await meter.AdmitTextAsync(100, caps, default);
        meter.RecordSpeech(2, 60, false);
        meter.RecordText(1, 70, 30, false);

        var cap = meter.Capacity(caps);
        Assert.Equal(clock.UtcNow, cap.At);
        Assert.Equal(Enum.GetValues<LimitWindowId>().OrderBy(x => x), cap.Windows.Select(w => w.Window).OrderBy(x => x));

        var speechMinute = Row(meter, caps, LimitWindowId.SpeechRequestsPerMinute);
        Assert.Equal((2, 2, 40), (speechMinute.Used, speechMinute.Limit, speechMinute.SecondsUntilFree));
        var hour = Row(meter, caps, LimitWindowId.SpeechAudioSecondsPerHour);
        Assert.Equal((60, 7_200, 0), (hour.Used, hour.Limit, hour.SecondsUntilFree));
        var textTokens = Row(meter, caps, LimitWindowId.TextTokensPerMinute);
        Assert.Equal((100, 8_000, 0), (textTokens.Used, textTokens.Limit, textTokens.SecondsUntilFree));
        Assert.Equal((2, 2_000), (Row(meter, caps, LimitWindowId.SpeechRequestsPerDay).Used, Row(meter, caps, LimitWindowId.SpeechRequestsPerDay).Limit));
        Assert.Equal((60, 28_800), (Row(meter, caps, LimitWindowId.SpeechAudioSecondsPerDay).Used, Row(meter, caps, LimitWindowId.SpeechAudioSecondsPerDay).Limit));
        Assert.Equal((1, 1_000), (Row(meter, caps, LimitWindowId.TextRequestsPerDay).Used, Row(meter, caps, LimitWindowId.TextRequestsPerDay).Limit));
        Assert.Equal((100, 200_000), (Row(meter, caps, LimitWindowId.TextTokensPerDay).Used, Row(meter, caps, LimitWindowId.TextTokensPerDay).Limit));
    }

    [Fact]
    public void A_full_daily_window_reports_the_seconds_to_the_next_utc_day()
    {
        var (_, meter) = NewMeter();
        var caps = new UsageCaps { AudioSecondsPerDay = 10 };
        meter.RecordSpeech(1, 10, false);
        Assert.Equal(12 * 3600, Row(meter, caps, LimitWindowId.SpeechAudioSecondsPerDay).SecondsUntilFree);
    }

    [Fact]
    public void Capacity_carries_numbers_only_no_free_text()
    {
        Assert.All(typeof(LimitWindowStatus).GetProperties(), p => Assert.NotEqual(typeof(string), p.PropertyType));
        Assert.All(typeof(ProviderCapacity).GetProperties(), p => Assert.NotEqual(typeof(string), p.PropertyType));
    }

    [Fact]
    public void The_new_reason_code_is_appended_without_moving_existing_numbers()
    {
        Assert.Equal(302, (int)ReasonCode.ProviderRateLimited);
        Assert.Equal(308, (int)ReasonCode.OfflineEngineFailed);
        Assert.Equal(309, (int)ReasonCode.ProviderLimitReached);
        Assert.Equal(400, (int)ReasonCode.EmptyTranscript);
    }
}
