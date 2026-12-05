using HighTemplar.Application;
using HighTemplar.Engine;
using HighTemplar.Persistence;
using HighTemplar.ViewModels;
using Xunit;

namespace HighTemplar.Tests;

public class TakeNoticeTests
{
    static TakeResult Take(TakeOutcome o, ReasonCode r) => new(Guid.NewGuid(), Guid.NewGuid(), o, r, null, InsertionOutcome.NotAttempted, InsertionStrategy.None, 0, 0);

    [Fact]
    public void A_missing_key_names_the_fix()
    {
        var text = TakeNotices.Describe(Take(TakeOutcome.Failed, ReasonCode.ProviderNotConfigured))!;
        Assert.Contains("No Groq key", text);
        Assert.Contains("Settings", text);
    }

    [Theory]
    [InlineData(TakeOutcome.Held, ReasonCode.HighTemplarTookFocus, "High Templar had focus")]
    [InlineData(TakeOutcome.Held, ReasonCode.TargetWindowChanged, "switched windows")]
    [InlineData(TakeOutcome.Failed, ReasonCode.ProviderAuth, "rejected the key")]
    [InlineData(TakeOutcome.NothingToInsert, ReasonCode.AudioTooShort, "too short")]
    [InlineData(TakeOutcome.InsertionUnconfirmed, ReasonCode.InsertionUnconfirmed, "clipboard")]
    public void Each_non_paste_outcome_has_its_own_message(TakeOutcome o, ReasonCode r, string contains) =>
        Assert.Contains(contains, TakeNotices.Describe(Take(o, r)));

    [Fact]
    public void Inserted_and_cancelled_takes_need_no_message()
    {
        Assert.Null(TakeNotices.Describe(Take(TakeOutcome.Inserted, ReasonCode.None)));
        Assert.Null(TakeNotices.Describe(Take(TakeOutcome.Cancelled, ReasonCode.Cancelled)));
    }

    [Fact]
    public void A_session_with_no_takes_explains_silence_but_one_with_takes_does_not()
    {
        var none = new SessionResult(Guid.NewGuid(), RecordingStyle.Tap, ReasonCode.NoSpeechDetected, []);
        Assert.Contains("No speech", TakeNotices.Describe(none));
        var some = none with { Takes = [Take(TakeOutcome.Inserted, ReasonCode.None)] };
        Assert.Null(TakeNotices.Describe(some));
    }
}

public class FinishedTakeTests
{
    sealed class Dictation : IDictationControl
    {
        public DictationState State { get; set; }
        public event Action<TakeResult>? TakeFinished;
        public event Action<SessionResult>? SessionFinished;
        public void Finish(TakeResult t) => TakeFinished?.Invoke(t);
        public void End(SessionResult s) => SessionFinished?.Invoke(s);
        public IReadOnlyList<ModeInfo> ListModes() => [];
        public void SelectMode(DictationMode m) { }
        public Task ToggleAsync() => Task.CompletedTask;
        public Task CancelAsync() => Task.CompletedTask;
    }

    sealed class Takes : ITakeActions
    {
        public int Lists;
        public Task<IReadOnlyList<TranscriptSummary>> ListAsync() { Lists++; return Task.FromResult<IReadOnlyList<TranscriptSummary>>([]); }
        public Task<string> CopyAsync(Guid id, bool raw) => Task.FromResult("");
        public Task<string> InsertAsync(Guid id, bool raw) => Task.FromResult("");
    }

    sealed class Meter : IUsageMeter
    {
        public void RecordSpeech(int r, double a, bool l) { }
        public void RecordText(int r, long i, long o, bool l) { }
        public UsageSnapshot Snapshot(UsageCaps caps) => new(default, 0, 0, 0, 0, 0, 0, 0, 0, false, false);
    }

    sealed class Settings : ISettingsSource { public DictationSettings Current { get; } = new(); }

    static TakeResult Take(TakeOutcome o, ReasonCode r) => new(Guid.NewGuid(), Guid.NewGuid(), o, r, null, InsertionOutcome.NotAttempted, InsertionStrategy.None, 0, 0);

    [Fact]
    public async Task A_failed_take_reloads_the_list_and_shows_the_reason_on_status_and_hud()
    {
        var d = new Dictation(); var t = new Takes();
        var vm = new CommandCenterViewModel(d, t, new Meter(), new Settings()) { NoticeDuration = TimeSpan.FromMilliseconds(50) };
        vm.Attach();
        await vm.OnTakeFinishedAsync(Take(TakeOutcome.Failed, ReasonCode.ProviderNotConfigured));
        Assert.Equal(1, t.Lists);
        Assert.Contains("No Groq key", vm.Status);
        Assert.Equal("Needs attention", vm.Hud.Label);
        Assert.True(vm.Hud.IsVisible);
        await Task.Delay(300);
        Assert.False(vm.Hud.IsVisible);
        Assert.Contains("No Groq key", vm.Status); // the status line keeps the explanation
    }

    [Fact]
    public async Task The_event_from_the_coordinator_reaches_the_view_model()
    {
        var d = new Dictation(); var t = new Takes();
        var vm = new CommandCenterViewModel(d, t, new Meter(), new Settings());
        vm.Attach();
        d.Finish(Take(TakeOutcome.Held, ReasonCode.HighTemplarTookFocus));
        for (int i = 0; i < 50 && !vm.Status.Contains("High Templar had focus"); i++) await Task.Delay(20);
        Assert.Contains("High Templar had focus", vm.Status);
        d.End(new SessionResult(Guid.NewGuid(), RecordingStyle.Tap, ReasonCode.NoSpeechDetected, []));
        Assert.Contains("No speech", vm.Status);
    }

    [Fact]
    public async Task A_pasted_take_clears_to_a_plain_status()
    {
        var vm = new CommandCenterViewModel(new Dictation(), new Takes(), new Meter(), new Settings());
        await vm.OnTakeFinishedAsync(Take(TakeOutcome.Inserted, ReasonCode.None));
        Assert.Equal("Pasted", vm.Status);
        Assert.Equal("", vm.Hud.Notice);
    }
}

public class GroqKeyStoreTests
{
    [Fact]
    public void Saving_a_key_marks_it_present_without_exposing_it_and_a_blank_cannot_erase_it()
    {
        using var dir = new TempDir();
        var store = new ProtectedSettingsStore(new ProtectedFile(dir.File("settings.dat"), new XorProtector()));
        Assert.False(store.HasGroqKey);
        Assert.False(store.SetGroqKey("   "));
        Assert.True(store.SetGroqKey("  gsk_abc  "));
        Assert.True(store.HasGroqKey);
        Assert.Equal("gsk_abc", ((IProviderSettings)store).GroqApiKey);
        Assert.False(store.SetGroqKey(""));
        Assert.Equal("gsk_abc", ((IProviderSettings)store).GroqApiKey);
        Assert.DoesNotContain("gsk_abc", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(dir.File("settings.dat"))));
    }
}
