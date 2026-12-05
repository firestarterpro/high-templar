using HighTemplar.Application;
using HighTemplar.Engine;
using Xunit;

namespace HighTemplar.Tests;

public class TargetEvaluatorTests
{
    static readonly TargetInfo Start = new() { WindowHandle = 1, ProcessId = 2, ControlKey = "c1", Class = TargetClass.PlainEditor };

    [Theory]
    [InlineData(ReasonCode.TargetWindowChanged)]
    [InlineData(ReasonCode.TargetControlChanged)]
    [InlineData(ReasonCode.TargetClosed)]
    [InlineData(ReasonCode.TargetElevated)]
    [InlineData(ReasonCode.TargetProtectedField)]
    [InlineData(ReasonCode.HighTemplarTookFocus)]
    [InlineData(ReasonCode.TargetUnsupported)]
    [InlineData(ReasonCode.UserSelectedOtherTarget)]
    public void The_eight_conditions_stay_distinct(ReasonCode expected)
    {
        var now = expected switch
        {
            ReasonCode.TargetWindowChanged => Start with { WindowHandle = 9 },
            ReasonCode.TargetControlChanged => Start with { ControlKey = "c2" },
            ReasonCode.TargetClosed => Start with { WindowExists = false },
            ReasonCode.TargetElevated => Start with { IsElevated = true },
            ReasonCode.TargetProtectedField => Start with { IsProtectedField = true },
            ReasonCode.HighTemplarTookFocus => Start with { IsHighTemplar = true },
            ReasonCode.TargetUnsupported => Start with { Supported = false },
            _ => Start with { UserSelectedOther = true }
        };
        Assert.Equal(expected, TargetEvaluator.Evaluate(Start, now));
        Assert.NotEqual("", TargetEvaluator.Explain(expected));
    }

    [Fact]
    public void Unchanged_destination_is_fine_and_unknown_control_evidence_is_not_a_change()
    {
        Assert.Equal(ReasonCode.None, TargetEvaluator.Evaluate(Start, Start));
        Assert.Equal(ReasonCode.None, TargetEvaluator.Evaluate(Start, Start with { ControlKey = "" }));
    }

    [Fact]
    public void Protected_field_wins_over_a_window_change_and_high_templar_focus_wins_over_window_change()
    {
        Assert.Equal(ReasonCode.TargetProtectedField, TargetEvaluator.Evaluate(Start, Start with { WindowHandle = 9, IsProtectedField = true }));
        Assert.Equal(ReasonCode.HighTemplarTookFocus, TargetEvaluator.Evaluate(Start, Start with { WindowHandle = 9, IsHighTemplar = true }));
    }

    [Fact]
    public void Elevated_target_is_fine_when_high_templar_is_elevated_too()
    {
        Assert.Equal(ReasonCode.None, TargetEvaluator.Evaluate(Start, Start with { IsElevated = true, SelfElevated = true }));
    }
}

public class InsertionPlannerTests
{
    static TargetInfo T(TargetClass c = TargetClass.PlainEditor) => new() { Class = c };

    [Fact]
    public void Password_field_is_refused_under_every_clipboard_policy()
    {
        foreach (var policy in Enum.GetValues<ClipboardPolicy>())
        {
            var plan = InsertionPlanner.Plan(T() with { IsProtectedField = true }, null, policy);
            Assert.True(plan.Refused);
            Assert.Equal(InsertionStrategy.None, plan.Strategy);
            Assert.Equal(ReasonCode.TargetProtectedField, plan.Reason);
        }
    }

    [Fact]
    public void Copy_only_policy_issues_no_input()
    {
        var plan = InsertionPlanner.Plan(T(), AppProfiles.Find("notepad"), ClipboardPolicy.CopyOnly);
        Assert.Equal(InsertionStrategy.CopyOnly, plan.Strategy);
        Assert.Equal(PasteChord.None, plan.Chord);
    }

    [Fact]
    public void Elevated_and_unsupported_targets_degrade_to_copy_only_with_their_reason()
    {
        var e = InsertionPlanner.Plan(T() with { IsElevated = true }, null, ClipboardPolicy.KeepDictatedText);
        Assert.Equal((InsertionStrategy.CopyOnly, ReasonCode.TargetElevated), (e.Strategy, e.Reason));
        var u = InsertionPlanner.Plan(T() with { Supported = false }, null, ClipboardPolicy.KeepDictatedText);
        Assert.Equal((InsertionStrategy.CopyOnly, ReasonCode.TargetUnsupported), (u.Strategy, u.Reason));
    }

    [Theory]
    [InlineData("windowsterminal", PasteChord.CtrlShiftV)]
    [InlineData("mintty", PasteChord.ShiftInsert)]
    [InlineData("putty", PasteChord.ShiftInsert)]
    public void Terminals_never_use_ctrl_v(string process, PasteChord chord)
    {
        var profile = AppProfiles.Find(process)!;
        var plan = InsertionPlanner.Plan(T(profile.Class), profile, ClipboardPolicy.KeepDictatedText);
        Assert.Equal(InsertionStrategy.TerminalPaste, plan.Strategy);
        Assert.Equal(chord, plan.Chord);
    }

    [Theory]
    [InlineData("notepad")] [InlineData("winword")] [InlineData("outlook")] [InlineData("msedge")] [InlineData("chrome")] [InlineData("code")]
    public void Standard_targets_use_clipboard_paste(string process)
    {
        var profile = AppProfiles.Find(process)!;
        var plan = InsertionPlanner.Plan(T(profile.Class), profile, ClipboardPolicy.KeepDictatedText);
        Assert.Equal((InsertionStrategy.ClipboardPaste, PasteChord.CtrlV), (plan.Strategy, plan.Chord));
    }

    [Fact]
    public void Uia_value_is_used_only_when_the_profile_allows_it_and_the_control_supports_it()
    {
        var allow = new AppProfile("custom", TargetClass.PlainEditor, AllowUiaValue: true);
        Assert.Equal(InsertionStrategy.UiaValue, InsertionPlanner.Plan(T() with { SupportsUiaValue = true }, allow, ClipboardPolicy.KeepDictatedText).Strategy);
        Assert.Equal(InsertionStrategy.ClipboardPaste, InsertionPlanner.Plan(T(), allow, ClipboardPolicy.KeepDictatedText).Strategy);
        Assert.Equal(InsertionStrategy.ClipboardPaste, InsertionPlanner.Plan(T() with { SupportsUiaValue = true }, AppProfiles.Find("notepad"), ClipboardPolicy.KeepDictatedText).Strategy);
    }

    [Fact]
    public void Profile_lookup_is_case_insensitive_and_data_driven()
    {
        Assert.NotNull(AppProfiles.Find("NOTEPAD"));
        Assert.Null(AppProfiles.Find("unknown"));
        var custom = new[] { new AppProfile("myeditor", TargetClass.ElectronEditor) };
        Assert.Equal(TargetClass.ElectronEditor, AppProfiles.Find("MyEditor", custom)!.Class);
    }

    [Fact]
    public void Clipboard_policies_never_restore_blindly()
    {
        Assert.Equal(ClipboardAction.CopyOnly, ClipboardPolicies.Decide(ClipboardPolicy.CopyOnly, false, InsertionOutcome.NotAttempted).Action);
        var keep = ClipboardPolicies.Decide(ClipboardPolicy.KeepDictatedText, false, InsertionOutcome.Confirmed);
        Assert.Equal(ClipboardAction.KeepDictated, keep.Action);
        Assert.Contains("Win+V", keep.Explanation);
        var rich = ClipboardPolicies.Decide(ClipboardPolicy.PreservePreviousText, true, InsertionOutcome.Confirmed);
        Assert.Equal((ClipboardAction.KeepDictated, ReasonCode.ClipboardRestoreSkippedRichContent), (rich.Action, rich.Reason));
        var unconfirmed = ClipboardPolicies.Decide(ClipboardPolicy.PreservePreviousText, false, InsertionOutcome.Unconfirmed);
        Assert.Equal((ClipboardAction.KeepDictated, ReasonCode.ClipboardRestoreSkippedUnconfirmed), (unconfirmed.Action, unconfirmed.Reason));
        Assert.Equal(ClipboardAction.RestorePrevious, ClipboardPolicies.Decide(ClipboardPolicy.PreservePreviousText, false, InsertionOutcome.Confirmed).Action);
    }
}

public class ModeAndLearningTests
{
    [Theory]
    [InlineData("explain this in layman's terms please", DictationMode.PlainEnglish)]
    [InlineData("Write me a prompt for a summarizer", DictationMode.PromptBuilder)]
    [InlineData("check the stack trace in the log", DictationMode.Coding)]
    [InlineData("just a normal sentence", DictationMode.Formal)]
    public void Auto_mode_selection_matches_the_prototype(string raw, DictationMode expected) =>
        Assert.Equal(expected, ModeSelector.Select(raw, DictationMode.Formal, auto: true));

    [Fact]
    public void Auto_off_keeps_the_current_mode()
    {
        Assert.Equal(DictationMode.Shorthand, ModeSelector.Select("check the stack trace", DictationMode.Shorthand, auto: false));
    }

    [Fact]
    public void Pinned_app_mode_preference_wins_over_the_default()
    {
        var book = new PreferenceBook();
        book.Observe(PreferenceKind.AppMode, "", "Coding", "code", teach: true);
        Assert.Equal(DictationMode.Coding, ModeSelector.Select("plain talk", DictationMode.Clean, true, book, "code"));
        Assert.Equal(DictationMode.Clean, ModeSelector.Select("plain talk", DictationMode.Clean, true, book, "notepad"));
    }

    [Fact]
    public void Learning_respects_levels_and_activates_after_repetition()
    {
        var off = new PreferenceBook { Learning = LearningLevel.Off };
        off.ObserveSpeech("Using GitHub", "app");
        Assert.Empty(off.Items);

        var book = new PreferenceBook();
        book.ObserveSpeech("We use GitHub and Psionic Storm", "app");
        Assert.Contains(book.Items, p => p.Value == "GitHub");
        Assert.Contains(book.Items, p => p.Value == "Psionic Storm");
        book.ObserveCorrection("send it to jon", "send it to John", "app");
        Assert.Contains(book.Relevant("app", PreferenceKind.Replacement), p => p.Input == "jon" && p.Value == "John");
        Assert.Equal(3, Enum.GetValues<DictationMode>().Count(m => (int)m is 0 or 1 or 7));
    }

    [Fact]
    public void Mode_numbers_match_the_prototype_for_migration()
    {
        Assert.Equal(1, (int)DictationMode.Clean);
        Assert.Equal(5, (int)DictationMode.Coding);
        Assert.Equal(7, (int)DictationMode.PromptBuilder);
    }
}

public class RecentTranscriptTests
{
    static async Task<MemoryStore> Seeded(int n)
    {
        var store = new MemoryStore();
        for (int i = 1; i <= n; i++)
            await store.SaveAsync(new Transcript { Id = Guid.NewGuid(), TakeId = Guid.NewGuid(), Captured = new DateTimeOffset(2026, 12, 5, 12, i, 0, TimeSpan.Zero), RawText = $"take {i}" }, default);
        return store;
    }

    [Fact]
    public async Task Only_the_newest_three_are_exposed_newest_first()
    {
        var recent = new RecentTranscripts(await Seeded(5));
        var list = await recent.ListAsync();
        Assert.Equal(["take 5", "take 4", "take 3"], list.Select(t => t.RawText));
        Assert.Equal([1, 2, 3], (await recent.SummariesAsync()).Select(s => s.Slot));
    }

    [Fact]
    public async Task Slots_select_and_out_of_range_selects_nothing()
    {
        var recent = new RecentTranscripts(await Seeded(2));
        Assert.Equal("take 1", (await recent.SelectSlotAsync(2))!.RawText);
        Assert.Equal("take 1", (await recent.GetSelectedAsync())!.RawText);
        Assert.Null(await recent.SelectSlotAsync(3));
        Assert.Null(await recent.SelectSlotAsync(0));
        Assert.Equal("take 1", (await recent.GetSelectedAsync())!.RawText);
    }

    [Fact]
    public async Task Default_selection_is_the_newest_and_old_ids_cannot_be_selected()
    {
        var store = await Seeded(5);
        var recent = new RecentTranscripts(store);
        Assert.Equal("take 5", (await recent.GetSelectedAsync())!.RawText);
        Assert.Null(await recent.SelectAsync(store.Items[0].Id)); // take 1 fell out of the window
    }
}

public class TranscriptUseCaseTests
{
    sealed record Ctx(Rig Rig, TranscriptUseCases Use, Transcript T);

    static async Task<Ctx> Make(Action<Rig>? configure = null)
    {
        var rig = new Rig([], configure);
        var t = new Transcript { Id = Guid.NewGuid(), TakeId = Guid.NewGuid(), Captured = rig.Clock.UtcNow, RawText = "raw words", TransformedText = "Raw words.", Mode = DictationMode.Clean, Transform = TransformOutcome.Succeeded };
        await rig.Store.SaveAsync(t, default);
        var use = new TranscriptUseCases(new RecentTranscripts(rig.Store), rig.Store, rig.Transform, rig.Retry, rig.Insertion, rig.Targets, rig.Settings, rig.Clock, rig.Diagnostics);
        return new(rig, use, t);
    }

    [Fact]
    public async Task Assigning_a_mode_never_touches_the_raw_text()
    {
        var c = await Make();
        var r = await c.Use.AssignModeAsync(c.T.Id, DictationMode.Formal);
        Assert.Equal(DictationMode.Formal, r.Value!.Mode);
        Assert.Equal("raw words", c.Rig.Store.Items.Single().RawText);
    }

    [Fact]
    public async Task Retransform_rewrites_from_the_raw_text_under_the_new_mode()
    {
        var c = await Make();
        c.Rig.Transform.Behavior = (raw, mode) => Task.FromResult($"{mode}:{raw}");
        var r = await c.Use.RetransformAsync(c.T.Id, DictationMode.Coding);
        Assert.True(r.Ok);
        Assert.Equal("Coding:raw words", c.Rig.Store.Items.Single().TransformedText);
        Assert.Equal("raw words", c.Rig.Store.Items.Single().RawText);
    }

    [Fact]
    public async Task Failed_retransform_keeps_raw_and_the_previous_rewrite()
    {
        var c = await Make(r => { });
        c.Rig.Transform.Behavior = (_, _) => throw ProviderErrors.FromHttpStatus(401);
        var r = await c.Use.RetransformAsync(c.T.Id, DictationMode.Formal);
        Assert.False(r.Ok);
        var stored = c.Rig.Store.Items.Single();
        Assert.Equal("raw words", stored.RawText);
        Assert.Equal("Raw words.", stored.TransformedText);
        Assert.Equal(TransformOutcome.Failed, stored.Transform);
    }

    [Fact]
    public async Task Raw_mode_retransform_clears_the_rewrite_without_a_provider_call()
    {
        var c = await Make();
        await c.Use.RetransformAsync(c.T.Id, DictationMode.Raw);
        Assert.Equal(0, c.Rig.Transform.Calls);
        Assert.Null(c.Rig.Store.Items.Single().TransformedText);
        Assert.Equal("raw words", c.Rig.Store.Items.Single().BestText);
    }

    [Fact]
    public async Task Copy_uses_the_best_text_or_the_raw_text_on_request()
    {
        var c = await Make();
        await c.Use.CopyAsync(c.T.Id);
        await c.Use.CopyAsync(c.T.Id, raw: true);
        Assert.Equal(["Raw words.", "raw words"], c.Rig.Insertion.Copied);
    }

    [Fact]
    public async Task Insert_again_records_the_outcome_on_the_transcript()
    {
        var c = await Make();
        var r = await c.Use.InsertAsync(c.T.Id);
        Assert.True(r.Ok);
        Assert.Equal("Raw words.", c.Rig.Insertion.Inserted.Single().Text);
        Assert.Equal(InsertionOutcome.Confirmed, c.Rig.Store.Items.Single().LastInsertion!.Outcome);
    }

    [Fact]
    public async Task Insert_again_refuses_when_high_templar_has_focus_or_the_field_is_protected()
    {
        var focus = await Make(r => r.Targets.Captured = r.Targets.Captured with { IsHighTemplar = true });
        var r1 = await focus.Use.InsertAsync(focus.T.Id);
        Assert.Equal(ReasonCode.HighTemplarTookFocus, r1.Reason);
        Assert.Empty(focus.Rig.Insertion.Inserted);

        var pw = await Make(r => r.Targets.Captured = r.Targets.Captured with { IsProtectedField = true });
        Assert.Equal(ReasonCode.TargetProtectedField, (await pw.Use.InsertAsync(pw.T.Id)).Reason);
        Assert.Empty(pw.Rig.Insertion.Inserted);
    }

    [Fact]
    public async Task Unknown_transcript_ids_fail_with_a_stable_reason()
    {
        var c = await Make();
        Assert.Equal(ReasonCode.TranscriptNotFound, (await c.Use.RetransformAsync(Guid.NewGuid())).Reason);
        Assert.Equal(ReasonCode.TranscriptNotFound, (await c.Use.InsertAsync(Guid.NewGuid())).Reason);
        Assert.Equal(ReasonCode.TranscriptNotFound, (await c.Use.CopyAsync(Guid.NewGuid())).Reason);
    }
}
