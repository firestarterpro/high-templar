using HighTemplar.Engine;
using HighTemplar.ViewModels;
using Xunit;

namespace HighTemplar.Tests;

public class Pass2AppNoticeAndRecoveryTests
{
    static CommandCenterViewModel Make(Pass2AppDictation d) =>
        new(d, new Pass2AppTakes(_ => Task.FromResult(Pass2AppTakes.Rows(0))), new Pass2AppMeter(), new Pass2AppSettings()) { NoticeDuration = TimeSpan.FromMilliseconds(40) };

    [Fact]
    public async Task The_hud_detail_carries_the_reason_behind_needs_attention_and_clears_with_the_notice()
    {
        var vm = Make(new Pass2AppDictation());
        var changed = new List<string>();
        vm.Hud.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);
        Assert.Equal("", vm.Hud.Detail);
        vm.ShowNotice("The text box changed before the text was ready. It is on the clipboard.");
        Assert.Equal("Needs attention", vm.Hud.Label);
        Assert.Equal("The text box changed before the text was ready. It is on the clipboard.", vm.Hud.Detail);
        Assert.Contains("Detail", changed);
        for (int i = 0; i < 100 && vm.Hud.Detail.Length > 0; i++) await Task.Delay(10);
        Assert.Equal("", vm.Hud.Detail);
        Assert.False(vm.Hud.IsVisible);
    }

    [Fact]
    public void The_hud_shows_no_detail_while_an_active_state_is_displayed()
    {
        var vm = Make(new Pass2AppDictation());
        vm.Hud.Notice = "An old problem";
        vm.Hud.State = DictationState.Listening;
        Assert.Equal("Listening", vm.Hud.Label);
        Assert.Equal("", vm.Hud.Detail);
    }

    [Fact]
    public async Task A_refused_start_reaches_the_user_as_a_hud_notice_with_the_reason()
    {
        var d = new Pass2AppDictation { ToggleResult = Result<Guid>.Fail(ReasonCode.AudioDeviceUnavailable, "No input device.") };
        var vm = Make(d);
        await vm.ToggleAsync();
        Assert.Equal(1, d.Toggles);
        Assert.Contains("microphone", vm.Hud.Notice);
        Assert.Equal(vm.Hud.Notice, vm.Hud.Detail);
        Assert.Equal(vm.Hud.Notice, vm.Status);
        Assert.Equal("Needs attention", vm.Hud.Label);
        Assert.DoesNotContain("No input device", vm.Status); // fixed text, nothing from the exception
    }

    [Fact]
    public async Task A_start_that_worked_and_a_control_with_no_result_support_show_no_notice()
    {
        var plain = Make(new Pass2AppDictation());
        await plain.ToggleAsync();
        Assert.Equal("", plain.Hud.Notice);

        var d = new Pass2AppDictation { State = DictationState.Listening };
        var running = Make(d);
        await running.ToggleAsync();
        Assert.Equal("", running.Hud.Notice);
        Assert.Equal("Listening", running.Status);
    }

    [Theory]
    [InlineData(ReasonCode.None, false)]
    [InlineData(ReasonCode.Cancelled, false)]
    [InlineData(ReasonCode.AudioDeviceUnavailable, true)]
    [InlineData(ReasonCode.AlreadyRunning, true)]
    [InlineData(ReasonCode.InternalError, true)]
    public void Start_failure_notices_exist_for_every_refusal_except_a_plain_cancel(ReasonCode reason, bool shown)
    {
        var text = TakeNotices.DescribeStartFailure(reason);
        Assert.Equal(shown, text is not null);
        var vm = Make(new Pass2AppDictation());
        vm.ReportStartFailure(reason);
        Assert.Equal(shown, vm.Hud.Notice.Length > 0);
    }

    [Fact]
    public async Task The_palette_toggle_says_why_a_start_was_refused()
    {
        var d = new Pass2AppDictation { ToggleResult = Result<Guid>.Fail(ReasonCode.AudioDeviceUnavailable, "x") };
        var palette = new PaletteViewModel(d);
        var text = await palette.ExecuteAsync(palette.Search("start").First());
        Assert.Contains("microphone", text);
        d.ToggleResult = Result<Guid>.Success(Guid.Empty);
        Assert.Equal("Toggled dictation", await palette.ExecuteAsync(palette.Search("start").First()));
    }

    sealed class Src(params InsertionTransaction[] list) : IRecoveryTransactions
    {
        public string? Copied;
        public IReadOnlyList<InsertionTransaction> Recent(int c) => list;
        public Task<string> CopyTextAsync(string t) { Copied = t; return Task.FromResult("Copied"); }
    }

    sealed class NoTakes : ITakeActions
    {
        public Task<IReadOnlyList<TranscriptSummary>> ListAsync() => Task.FromResult<IReadOnlyList<TranscriptSummary>>([]);
        public Task<string> CopyAsync(Guid id, bool raw) => Task.FromResult("");
        public Task<string> InsertAsync(Guid id, bool raw) => Task.FromResult("");
    }

    [Fact]
    public async Task Recovery_never_shows_or_copies_text_meant_for_a_password_field()
    {
        const string secret = "synthetic-secret-words";
        var byReason = new InsertionTransaction(Guid.NewGuid(), new TargetInfo(), secret, InsertionStrategy.None, InsertionOutcome.Refused, ReasonCode.TargetProtectedField, secret);
        var byTarget = new InsertionTransaction(Guid.NewGuid(), new TargetInfo { IsProtectedField = true }, secret, InsertionStrategy.None, InsertionOutcome.Held, ReasonCode.TargetWindowChanged, secret);
        var src = new Src(byReason, byTarget);
        var vm = new RecoveryViewModel(new NoTakes(), src);
        await vm.RefreshAsync();

        Assert.Equal(2, vm.Attempts.Count);
        Assert.All(vm.Attempts, a =>
        {
            Assert.True(a.IsProtected);
            Assert.False(a.CanCopy);
            Assert.Equal("", a.Text);
            Assert.Equal(RecoveryViewModel.ProtectedPlaceholder, a.Preview);
            Assert.DoesNotContain(secret, a.Preview + a.Explanation + a.Text);
        });
        await vm.CopyAttemptAsync(0);
        await vm.CopyAttemptAsync(1);
        Assert.Null(src.Copied);
        Assert.Contains("password", vm.Message);
        Assert.DoesNotContain(secret, vm.Message);
    }

    [Fact]
    public async Task Recovery_still_shows_and_copies_an_ordinary_held_attempt()
    {
        var held = new InsertionTransaction(Guid.NewGuid(), new TargetInfo(), "kept text", InsertionStrategy.CopyOnly, InsertionOutcome.Held, ReasonCode.TargetWindowChanged, "kept text");
        var src = new Src(held);
        var vm = new RecoveryViewModel(new NoTakes(), src);
        await vm.RefreshAsync();
        var a = Assert.Single(vm.Attempts);
        Assert.False(a.IsProtected);
        Assert.True(a.CanCopy);
        Assert.Equal("kept text", a.Preview);
        await vm.CopyAttemptAsync(0);
        Assert.Equal("kept text", src.Copied);
    }
}
