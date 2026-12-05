using HighTemplar.Engine;

namespace HighTemplar.Tests;

public class DestinationReasonTests
{
    static TargetSnapshot Start => Targets.Notepad;

    [Fact] public void Same_target_is_ok() => Assert.Equal(ReasonCode.None, TargetEvaluator.Evaluate(Start, Start));
    [Fact] public void Window_changed() => Assert.Equal(ReasonCode.TargetWindowChanged, TargetEvaluator.Evaluate(Start, Start with { WindowHandle = 200, ProcessId = 11 }));
    [Fact] public void Control_changed() => Assert.Equal(ReasonCode.EditableControlChanged, TargetEvaluator.Evaluate(Start, Start with { ControlId = "edit2" }));
    [Fact] public void Closed() => Assert.Equal(ReasonCode.TargetClosed, TargetEvaluator.Evaluate(Start, Start with { WindowExists = false }));
    [Fact] public void Elevated() => Assert.Equal(ReasonCode.TargetElevated, TargetEvaluator.Evaluate(Start, Start with { IsElevatedAboveUs = true }));
    [Fact] public void Protected() => Assert.Equal(ReasonCode.ProtectedField, TargetEvaluator.Evaluate(Start, Start with { IsProtectedField = true }));
    [Fact] public void Ht_took_focus() => Assert.Equal(ReasonCode.HighTemplarTookFocus, TargetEvaluator.Evaluate(Start, Start with { IsHighTemplarWindow = true, WindowHandle = 5 }));
    [Fact] public void Unsupported() => Assert.Equal(ReasonCode.UnsupportedTarget, TargetEvaluator.Evaluate(Start, Start with { IsEditable = false }));
    [Fact] public void User_selected_other() => Assert.Equal(ReasonCode.UserSelectedOtherTarget, TargetEvaluator.Evaluate(Start, Start with { WindowHandle = 9 }, userSelectedOtherTarget: true));

    [Fact]
    public void Eight_target_reasons_are_distinct_and_described()
    {
        var all = new[] { ReasonCode.TargetWindowChanged, ReasonCode.EditableControlChanged, ReasonCode.TargetClosed, ReasonCode.TargetElevated,
            ReasonCode.ProtectedField, ReasonCode.HighTemplarTookFocus, ReasonCode.UnsupportedTarget, ReasonCode.UserSelectedOtherTarget };
        Assert.Equal(8, all.Distinct().Count());
        Assert.All(all, c => Assert.True(Reasons.IsTarget(c)));
        Assert.Equal(8, all.Select(Reasons.Describe).Distinct().Count());
    }
}

public class StrategyTests
{
    static InsertionPlan Plan(string process, TargetCapabilities caps = TargetCapabilities.AcceptsPaste, ClipboardPolicy p = ClipboardPolicy.KeepDictatedText, bool? editable = null) =>
        StrategySelector.Select(new TargetSnapshot(1, 1, process, "c", Capabilities: caps, IsEditable: editable), p);

    [Theory]
    [InlineData("notepad")] [InlineData("WINWORD.EXE")] [InlineData("outlook")] [InlineData("msedge")]
    [InlineData("chrome")] [InlineData("Code")] [InlineData("unknown-app")]
    public void Editors_use_clipboard_paste_with_ctrl_v(string process)
    {
        var plan = Plan(process);
        Assert.Equal(InsertionStrategy.ClipboardPaste, plan.Strategy);
        Assert.Equal(PasteGesture.CtrlV, plan.Gesture);
    }

    [Fact]
    public void Windows_terminal_avoids_plain_ctrl_v()
    {
        var plan = Plan("WindowsTerminal", TargetCapabilities.IsTerminal | TargetCapabilities.AcceptsPaste);
        Assert.Equal(InsertionStrategy.TerminalPaste, plan.Strategy);
        Assert.Equal(PasteGesture.CtrlShiftV, plan.Gesture);
    }

    [Fact]
    public void Git_bash_mintty_uses_shift_insert()
    {
        var plan = Plan("mintty", TargetCapabilities.IsTerminal);
        Assert.Equal(InsertionStrategy.TerminalPaste, plan.Strategy);
        Assert.Equal(PasteGesture.ShiftInsert, plan.Gesture);
    }

    [Fact]
    public void Elevated_target_is_copy_only_with_reason()
    {
        var plan = StrategySelector.Select(new TargetSnapshot(1, 1, "notepad", "c", IsElevatedAboveUs: true), ClipboardPolicy.KeepDictatedText);
        Assert.Equal(InsertionStrategy.CopyOnly, plan.Strategy);
        Assert.Equal(ReasonCode.TargetElevated, plan.Reason);
        Assert.False(plan.IssuesInput);
    }

    [Fact]
    public void Non_editable_target_is_copy_only()
    {
        var plan = Plan("notepad", editable: false);
        Assert.Equal(InsertionStrategy.CopyOnly, plan.Strategy);
        Assert.Equal(ReasonCode.UnsupportedTarget, plan.Reason);
    }

    [Fact]
    public void Copy_only_policy_never_issues_input()
    {
        var plan = Plan("notepad", p: ClipboardPolicy.CopyOnly);
        Assert.Equal(InsertionStrategy.CopyOnly, plan.Strategy);
        Assert.False(plan.IssuesInput);
    }

    [Fact]
    public void Uia_value_write_only_when_profile_and_target_allow()
    {
        Assert.Equal(InsertionStrategy.UiaValueWrite,
            Plan("mspaint-uia-sample", TargetCapabilities.UiaValueWritable | TargetCapabilities.AcceptsPaste).Strategy);
        Assert.Equal(InsertionStrategy.ClipboardPaste,
            Plan("mspaint-uia-sample", TargetCapabilities.UiaValueWritable | TargetCapabilities.IsRichText | TargetCapabilities.AcceptsPaste).Strategy);
        Assert.Equal(InsertionStrategy.ClipboardPaste, Plan("notepad", TargetCapabilities.UiaValueWritable | TargetCapabilities.AcceptsPaste).Strategy);
    }

    [Fact]
    public void Password_fields_are_refused_by_selector_even_for_copy_only_policy()
    {
        foreach (var policy in Enum.GetValues<ClipboardPolicy>())
        {
            var plan = StrategySelector.Select(new TargetSnapshot(1, 1, "notepad", "c", IsProtectedField: true), policy);
            Assert.Equal(InsertionStrategy.Refused, plan.Strategy);
            Assert.Equal(ReasonCode.ProtectedField, plan.Reason);
        }
        Assert.True(PasswordGuard.IsRefused(new TargetSnapshot(1, 1, "x", null, IsProtectedField: true)));
    }

    [Fact]
    public async Task Pipeline_never_touches_input_or_clipboard_for_password_field()
    {
        var rig = new Rig();
        rig.Targets.Current = Targets.Notepad with { IsProtectedField = true };
        var outcome = await rig.Pipeline.InsertAsync(Guid.NewGuid(), "secret?", Targets.Notepad, ClipboardPolicy.KeepDictatedText, false, default);
        Assert.Equal(InsertionStatus.Refused, outcome.Status);
        Assert.Equal(ReasonCode.ProtectedField, outcome.Reason);
        Assert.Empty(rig.Insertion.Requests);
        Assert.Empty(rig.Clipboard.Writes);
    }

    [Fact]
    public void App_profiles_roundtrip_through_json()
    {
        var json = AppProfiles.ToJson(AppProfiles.Builtin);
        var back = AppProfiles.FromJson(json);
        Assert.Equal(AppProfiles.Builtin.Count, back.Count);
        Assert.Equal(PasteGesture.ShiftInsert, AppProfiles.Match("mintty", back).Gesture);
    }

    [Fact]
    public void Builtin_profiles_cover_required_apps()
    {
        foreach (var id in new[] { "notepad", "word", "outlook", "browser", "electron-editor", "windows-terminal", "mintty", "elevated" })
            Assert.Contains(AppProfiles.Builtin, p => p.Id == id);
    }
}

public class InsertionOutcomeTests
{
    [Fact]
    public async Task Changed_target_does_not_insert_and_keeps_text_recoverable_on_clipboard()
    {
        var rig = new Rig();
        rig.Targets.Current = Targets.Notepad with { WindowHandle = 999, ProcessId = 99 };
        var o = await rig.Pipeline.InsertAsync(Guid.NewGuid(), "hi", Targets.Notepad, ClipboardPolicy.KeepDictatedText, false, default);
        Assert.Equal(ReasonCode.TargetWindowChanged, o.Reason);
        Assert.Equal(InsertionStatus.Copied, o.Status);
        Assert.Empty(rig.Insertion.Requests);
        Assert.Equal("hi", Assert.Single(rig.Clipboard.Writes));
    }

    [Fact]
    public async Task Unconfirmed_input_is_not_reported_as_success()
    {
        var rig = new Rig();
        rig.Insertion.Confirmation = InsertionConfirmation.Unconfirmed;
        var o = await rig.Pipeline.InsertAsync(Guid.NewGuid(), "hi", Targets.Notepad, ClipboardPolicy.KeepDictatedText, false, default);
        Assert.Equal(InsertionStatus.Unconfirmed, o.Status);
        Assert.False(o.IsSuccess);
        Assert.Equal(ReasonCode.InsertionUnconfirmed, o.Reason);
    }

    [Fact]
    public async Task Coordinator_marks_failed_insertion_recoverable()
    {
        var rig = new Rig();
        rig.Insertion.Confirmation = InsertionConfirmation.Failed;
        var result = await rig.TapAsync();
        Assert.Equal(DictationState.Failed, result.FinalState);
        var t = Assert.Single(await rig.Store.GetRecentAsync(3, default));
        Assert.Equal(TranscriptStatus.InsertFailed, t.Status);
        Assert.Equal("hello world", t.RawText);
    }

    [Fact]
    public async Task Elevated_target_copies_and_reports_limit()
    {
        var rig = new Rig();
        rig.Targets.Current = Targets.Notepad with { IsElevatedAboveUs = true };
        var o = await rig.Pipeline.InsertAsync(Guid.NewGuid(), "hi", Targets.Notepad, ClipboardPolicy.KeepDictatedText, false, default);
        Assert.Equal(InsertionStatus.Copied, o.Status);
        Assert.Equal(ReasonCode.TargetElevated, o.Reason);
        Assert.Empty(rig.Insertion.Requests);
    }
}

public class ClipboardPolicyTests
{
    [Fact]
    public void Keep_dictated_text_never_restores()
    {
        var p = ClipboardPolicyDecider.Plan(ClipboardPolicy.KeepDictatedText, new(ClipboardKind.Text, "old", 1));
        Assert.True(p.PlaceDictatedText);
        Assert.False(p.RestoreAfterConfirmedInsert);
    }

    [Fact]
    public void Keep_dictated_text_flags_replacing_non_text()
    {
        var p = ClipboardPolicyDecider.Plan(ClipboardPolicy.KeepDictatedText, new(ClipboardKind.Image, null, 1));
        Assert.Equal(ReasonCode.ClipboardPreviousContentReplaced, p.Reason);
    }

    [Fact]
    public void Preserve_previous_text_restores_text()
    {
        var p = ClipboardPolicyDecider.Plan(ClipboardPolicy.PreservePreviousText, new(ClipboardKind.Text, "old", 1));
        Assert.True(p.RestoreAfterConfirmedInsert);
        Assert.Equal("old", p.PreviousText);
    }

    [Theory]
    [InlineData(ClipboardKind.Image)] [InlineData(ClipboardKind.Files)] [InlineData(ClipboardKind.Rich)] [InlineData(ClipboardKind.Unknown)]
    public void Preserve_previous_never_overwrites_non_text(ClipboardKind kind)
    {
        var p = ClipboardPolicyDecider.Plan(ClipboardPolicy.PreservePreviousText, new(kind, null, 1));
        Assert.False(p.MayOverwrite);
        Assert.False(p.IssueInput);
        Assert.Equal(ReasonCode.ClipboardPreviousContentNotRestorable, p.Reason);
    }

    [Fact]
    public void Copy_only_issues_no_input()
    {
        var p = ClipboardPolicyDecider.Plan(ClipboardPolicy.CopyOnly, new(ClipboardKind.Text, "old", 1));
        Assert.False(p.IssueInput);
        Assert.True(p.PlaceDictatedText);
    }

    [Fact]
    public void Restore_requires_confirmation_and_unchanged_clipboard()
    {
        var plan = ClipboardPolicyDecider.Plan(ClipboardPolicy.PreservePreviousText, new(ClipboardKind.Text, "old", 1));
        Assert.Equal(ReasonCode.None, ClipboardPolicyDecider.CanRestore(plan, true, 5, 5));
        Assert.Equal(ReasonCode.InsertionUnconfirmed, ClipboardPolicyDecider.CanRestore(plan, false, 5, 5));
        Assert.Equal(ReasonCode.ClipboardChangedByOther, ClipboardPolicyDecider.CanRestore(plan, true, 5, 6));
    }

    [Fact]
    public async Task Pipeline_restores_previous_text_only_after_confirmed_insert()
    {
        var rig = new Rig();
        rig.Clipboard.Current = new(ClipboardKind.Text, "previous", 1);
        var o = await rig.Pipeline.InsertAsync(Guid.NewGuid(), "dictated", Targets.Notepad, ClipboardPolicy.PreservePreviousText, false, default);
        Assert.Equal(InsertionStatus.Inserted, o.Status);
        Assert.Equal("previous", rig.Clipboard.Restored);
    }

    [Fact]
    public async Task Pipeline_does_not_restore_when_unconfirmed()
    {
        var rig = new Rig();
        rig.Clipboard.Current = new(ClipboardKind.Text, "previous", 1);
        rig.Insertion.Confirmation = InsertionConfirmation.Unconfirmed;
        await rig.Pipeline.InsertAsync(Guid.NewGuid(), "dictated", Targets.Notepad, ClipboardPolicy.PreservePreviousText, false, default);
        Assert.Null(rig.Clipboard.Restored);
        Assert.Equal("dictated", rig.Clipboard.Current.Text);
    }

    [Fact]
    public async Task Pipeline_refuses_to_destroy_image_clipboard()
    {
        var rig = new Rig();
        rig.Clipboard.Current = new(ClipboardKind.Image, null, 1);
        var o = await rig.Pipeline.InsertAsync(Guid.NewGuid(), "dictated", Targets.Notepad, ClipboardPolicy.PreservePreviousText, false, default);
        Assert.Equal(InsertionStatus.Failed, o.Status);
        Assert.Equal(ReasonCode.ClipboardPreviousContentNotRestorable, o.Reason);
        Assert.Empty(rig.Clipboard.Writes);
        Assert.Empty(rig.Insertion.Requests);
    }

    [Fact]
    public async Task Copy_only_policy_copies_and_sends_no_input()
    {
        var rig = new Rig();
        var o = await rig.Pipeline.InsertAsync(Guid.NewGuid(), "dictated", Targets.Notepad, ClipboardPolicy.CopyOnly, false, default);
        Assert.Equal(InsertionStatus.Copied, o.Status);
        Assert.Empty(rig.Insertion.Requests);
        Assert.Equal("dictated", Assert.Single(rig.Clipboard.Writes));
    }
}
