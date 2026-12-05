using System.Text;
using System.Text.Json;
using HighTemplar.Application.Providers;
using HighTemplar.Engine;
using HighTemplar.Persistence;
using Xunit;

namespace HighTemplar.Tests;

public class ModeCatalogTests
{
    [Fact]
    public void Console_modes_fill_six_slots_in_order_then_prefix_modes()
    {
        var v = ModeCatalog.Visible;
        Assert.Equal(11, v.Count);
        Assert.Equal([DictationMode.Raw, DictationMode.Clean, DictationMode.CodexAgent, DictationMode.CopilotChat, DictationMode.Tight, DictationMode.Handoff],
            v.Where(m => m.Tier == ModeTier.Core).Select(m => m.Mode));
        Assert.Equal([1, 2, 3, 4, 5, 6], v.Where(m => m.Tier == ModeTier.Core).Select(m => m.Slot));
        Assert.Equal(5, v.Count(m => m.Tier == ModeTier.Prefix));
    }

    [Theory]
    [InlineData(DictationMode.Shorthand, DictationMode.Tight)]
    [InlineData(DictationMode.LlmLowUsage, DictationMode.Tight)]
    [InlineData(DictationMode.PromptBuilder, DictationMode.CodexAgent)]
    [InlineData(DictationMode.Coding, DictationMode.CodexAgent)]
    [InlineData(DictationMode.Formal, DictationMode.Clean)]
    [InlineData(DictationMode.Clean, DictationMode.Clean)]
    [InlineData(DictationMode.PlainEnglish, DictationMode.PlainEnglish)]
    public void Retired_modes_map_forward(DictationMode from, DictationMode to) => Assert.Equal(to, ModeCatalog.Canonical(from));

    [Fact]
    public void Prototype_numbers_are_never_reused()
    {
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7], new[] { DictationMode.Raw, DictationMode.Clean, DictationMode.Shorthand, DictationMode.PlainEnglish,
            DictationMode.Formal, DictationMode.Coding, DictationMode.LlmLowUsage, DictationMode.PromptBuilder }.Select(m => (int)m));
        Assert.Equal(8, (int)DictationMode.CodexAgent);
        Assert.Equal(13, (int)DictationMode.Tight);
        Assert.DoesNotContain(Enum.GetValues<DictationMode>(), m => (int)m == 12);
        Assert.Equal(Enum.GetValues<DictationMode>().Length, ModeCatalog.All.Count);
    }

    [Fact]
    public void Prefixes_are_unique_and_every_mode_has_a_prompt_or_is_not_a_model_mode()
    {
        var prefixes = ModeCatalog.All.SelectMany(m => m.Prefixes).ToList();
        Assert.Equal(prefixes.Count, prefixes.Distinct().Count());
        foreach (var m in ModeCatalog.All.Where(m => m.MapsTo is null && m.Path is ModePath.Model or ModePath.RulesFirst))
            Assert.False(string.IsNullOrWhiteSpace(ModePrompts.For(m.Mode)));
    }

    [Fact]
    public void Strict_record_is_rules_only_and_the_agent_modes_validate_literals()
    {
        Assert.Equal(ModePath.RulesOnly, ModeCatalog.Get(DictationMode.StrictRecord).Path);
        Assert.Equal(ModePath.NoCall, ModeCatalog.Get(DictationMode.Raw).Path);
        Assert.All(new[] { DictationMode.CodexAgent, DictationMode.Tight, DictationMode.Handoff }, m => Assert.True(ModeCatalog.Get(m).ValidateLiterals));
        Assert.Equal(1500, new UsageCaps().ClipboardTokenCap);
    }
}

public class PrefixRouterTests
{
    [Theory]
    [InlineData("Grocery: milk, eggs and bread", DictationMode.GroceryList, "milk, eggs and bread")]
    [InlineData("GROCERY, two apples", DictationMode.GroceryList, "two apples")]
    [InlineData("Grocry: milk", DictationMode.GroceryList, "milk")]
    [InlineData("Text clip: explain this simply", DictationMode.ClipToText, "explain this simply")]
    [InlineData("text clip explain this simply", DictationMode.ClipToText, "explain this simply")]
    [InlineData("Quick text: running late", DictationMode.FastText, "running late")]
    [InlineData("Hype: lets go", DictationMode.Banter, "lets go")]
    [InlineData("Roast, my buddy", DictationMode.Banter, "my buddy")]
    [InlineData("Strict record: ref 12 at 7:30", DictationMode.StrictRecord, "ref 12 at 7:30")]
    public void Spoken_prefixes_pick_the_mode_and_are_stripped(string heard, DictationMode mode, string rest)
    {
        var m = PrefixRouter.Route(heard);
        Assert.Equal(mode, m!.Mode);
        Assert.Equal(rest, m.Remainder);
    }

    [Theory]
    [InlineData("Grocery stores are closed today")]
    [InlineData("Grocery:")]
    [InlineData("Hype is a strong word")]
    [InlineData("I need to fix the build")]
    [InlineData("")]
    public void Ordinary_speech_is_not_hijacked(string heard) => Assert.Null(PrefixRouter.Route(heard));
}

public class GlossaryTests
{
    static GlossaryEntry Probe() => new(GlossaryKind.Tool, "Patch Probe", ["patch probe", "the patcher"], @"C:\x\patch-probe", "applies reviewed changes and indexes drive metadata");
    static Glossary G(params GlossaryEntry[] e) => new(e);

    [Fact]
    public void Exact_alias_is_replaced_by_code_with_the_canonical_name()
    {
        var hits = GlossaryMatcher.Match("run the patcher on it", G(Probe()), DictationMode.CodexAgent, "");
        Assert.Equal(HitKind.Exact, hits.Single().Kind);
        Assert.Equal("run Patch Probe on it", TermResolver.Apply("run the patcher on it", hits));
    }

    [Fact]
    public void Confident_fuzzy_matches_are_substituted_and_weak_ones_are_not()
    {
        var hits = GlossaryMatcher.Match("open pach probe now", G(Probe()), DictationMode.CodexAgent, "");
        Assert.Equal(HitKind.Fuzzy, hits.Single().Kind);
        Assert.True(hits.Single().Score >= GlossaryMatcher.SilentFloor);
        Assert.Equal("open Patch Probe now", TermResolver.Apply("open pach probe now", hits));
        Assert.Empty(GlossaryMatcher.Match("open watch tower now", G(Probe()), DictationMode.CodexAgent, ""));
    }

    [Fact]
    public void Exact_only_never_applies_fuzzy_matches_for_strict_record()
    {
        var hits = GlossaryMatcher.Match("open pach probe now", G(Probe()), DictationMode.StrictRecord, "");
        Assert.Equal("open pach probe now", TermResolver.Apply("open pach probe now", hits, exactOnly: true));
    }

    [Fact]
    public void Forgotten_references_yield_candidates_not_substitutions()
    {
        var text = "run that script that indexes my drive metadata";
        var hits = GlossaryMatcher.Match(text, G(Probe()), DictationMode.CodexAgent, "");
        var c = Assert.Single(hits);
        Assert.Equal(HitKind.Candidate, c.Kind);
        Assert.Equal(text, TermResolver.Apply(text, hits));
    }

    [Fact]
    public void Entries_can_be_scoped_to_modes_and_apps()
    {
        var scoped = Probe() with { Modes = [DictationMode.CodexAgent], Apps = ["code"] };
        Assert.Single(GlossaryMatcher.Match("patch probe", G(scoped), DictationMode.CodexAgent, "CODE"));
        Assert.Empty(GlossaryMatcher.Match("patch probe", G(scoped), DictationMode.Clean, "code"));
        Assert.Empty(GlossaryMatcher.Match("patch probe", G(scoped), DictationMode.CodexAgent, "notepad"));
    }
}

public class ContextPackTests
{
    static TargetInfo App => new() { AppLabel = "Editor", Class = TargetClass.ElectronEditor };
    static GlossaryHit Hit(string name, string path) => new(new(GlossaryKind.Repo, name, [name.ToLowerInvariant()], path), HitKind.Exact, 1, 0, 1, name);

    [Fact]
    public void The_pack_stays_within_the_mode_budget_and_keeps_the_best_hits()
    {
        var hits = Enumerable.Range(0, 100).Select(i => Hit($"Project{i}", $@"C:\work\project-number-{i}\deep\folder")).ToList();
        var pack = ContextPackBuilder.Build(ModeCatalog.Get(DictationMode.CopilotChat), hits, [], App, null, 1500);
        Assert.InRange(pack.EstimatedTokens, 1, 300);
        Assert.Contains("known: Project0", pack.Lines[0] + string.Join("|", pack.Lines));
        Assert.True(pack.Lines.Count < 100);
    }

    [Fact]
    public void Standing_rules_apply_only_to_their_modes()
    {
        var rules = new[] { new StandingRule("never delete permanently", [DictationMode.CodexAgent]), new StandingRule("be brief") };
        var codex = ContextPackBuilder.Build(ModeCatalog.Get(DictationMode.CodexAgent), [], rules, App, null, 1500);
        var chat = ContextPackBuilder.Build(ModeCatalog.Get(DictationMode.CopilotChat), [], rules, App, null, 1500);
        Assert.Contains("rule: never delete permanently", codex.Lines);
        Assert.DoesNotContain("rule: never delete permanently", chat.Lines);
        Assert.Contains("rule: be brief", chat.Lines);
    }

    [Fact]
    public void Modes_without_a_budget_get_no_pack_and_clipboard_is_only_used_by_modes_that_declare_it()
    {
        var raw = ContextPackBuilder.Build(ModeCatalog.Get(DictationMode.StrictRecord), [Hit("X", "p")], [], App, "clip", 1500);
        Assert.Empty(raw.Lines);
        Assert.False(raw.ClipboardUsed);
        var chat = ContextPackBuilder.Build(ModeCatalog.Get(DictationMode.CopilotChat), [], [], App, "clip", 1500);
        Assert.False(chat.ClipboardUsed);
        var codex = ContextPackBuilder.Build(ModeCatalog.Get(DictationMode.CodexAgent), [], [], App, "an error trace", 1500);
        Assert.True(codex.ClipboardUsed);
        Assert.Equal("an error trace", codex.Clipboard);
    }

    [Fact]
    public void Clipboard_is_masked_and_capped_by_the_adjustable_cap()
    {
        var spec = ModeCatalog.Get(DictationMode.ClipToText);
        var masked = ContextPackBuilder.Build(spec, [], [], App, "key gsk_abcdefghijklmnopqrstuvwxyz0123 and password: hunter2 ok", 1500);
        Assert.True(masked.ClipboardMasked);
        Assert.DoesNotContain("gsk_abc", masked.Clipboard);
        Assert.DoesNotContain("hunter2", masked.Clipboard);
        var big = string.Concat(Enumerable.Repeat("word ", 4000));
        var capped = ContextPackBuilder.Build(spec, [], [], App, big, 1500);
        Assert.True(capped.ClipboardTruncated);
        Assert.InRange(capped.Clipboard!.Length, 5000, 6100);
        var roomy = ContextPackBuilder.Build(spec, [], [], App, big, 3000);
        Assert.True(roomy.Clipboard!.Length > capped.Clipboard.Length);
    }

    [Theory]
    [InlineData("Authorization: Bearer abcdefghijklmnopqrstuvwxyz123456")]
    [InlineData("token = abc123def456")]
    [InlineData("sk-abcdefghijklmnop1234")]
    [InlineData("0123456789abcdef0123456789abcdef01234567")]
    public void Key_like_strings_are_redacted(string text) => Assert.True(ClipboardGuard.Prepare(text, 1500).Masked);

    [Fact]
    public void Ordinary_clipboard_text_passes_through_unchanged()
    {
        var p = ClipboardGuard.Prepare("Please fix the build in src/App.cs by Friday", 1500);
        Assert.False(p.Masked);
        Assert.False(p.Truncated);
        Assert.Equal("Please fix the build in src/App.cs by Friday", p.Text);
    }
}

public class LiteralValidatorTests
{
    [Fact]
    public void Dropped_paths_flags_numbers_and_quotes_are_caught()
    {
        var src = @"run build in C:\Work\app with --force on port 8080 and call it ""Release Candidate""";
        Assert.True(LiteralValidator.Validate(src, @"Run the build in C:\Work\app with --force on port 8080 and name it ""Release Candidate"".").Ok);
        Assert.Contains(@"C:\Work\app", LiteralValidator.Validate(src, "Run the build with --force on 8080 as Release Candidate").MissingLiterals);
        Assert.Contains("--force", LiteralValidator.Validate(src, @"Run the build in C:\Work\app on 8080 ""Release Candidate""").MissingLiterals);
        Assert.Contains("8080", LiteralValidator.Validate(src, @"Run in C:\Work\app with --force ""Release Candidate""").MissingLiterals);
    }

    [Fact]
    public void Invented_paths_are_rejected_but_glossary_paths_are_allowed()
    {
        Assert.False(LiteralValidator.Validate("fix the indexer", "Fix src/invented/indexer.py").Ok);
        Assert.Contains("src/invented/indexer.py", LiteralValidator.Validate("fix the indexer", "Fix src/invented/indexer.py").UnknownPaths);
        Assert.True(LiteralValidator.Validate("fix the indexer", "Fix src/tools/indexer.py", ["src/tools/indexer.py"]).Ok);
        Assert.True(LiteralValidator.Validate("fix src/a/b.cs", "Fix src/a/b.cs").Ok);
    }

    [Fact]
    public void Matching_is_case_insensitive_and_ignores_trailing_punctuation()
    {
        Assert.True(LiteralValidator.Validate("see https://example.com/x, then 42.", "See HTTPS://EXAMPLE.COM/X and 42").Ok);
    }
}

public class TextRulesTests
{
    [Fact]
    public void Fillers_spoken_punctuation_and_casing_are_handled_by_rules()
    {
        var r = TextRules.Clean("um so i went to the store question mark new line next thing");
        Assert.Contains("I went", r.Text);
        Assert.StartsWith("So", r.Text);
        Assert.Contains("\n", r.Text);
        Assert.Contains("?", r.Text);
        Assert.True(r.Confident);
        Assert.Equal("Hello world.", TextRules.Clean("hello world").Text);
        Assert.Equal("Done!", TextRules.Clean("done exclamation point").Text);
    }

    [Theory]
    [InlineData("send it to john no wait send it to mary")]
    [InlineData("scratch that, use the other one")]
    [InlineData("the the report is ready")]
    public void Self_corrections_and_stutters_are_not_confident_so_the_model_decides(string raw) => Assert.False(TextRules.Clean(raw).Confident);

    [Fact]
    public void Learned_replacements_apply_to_whole_words_only()
    {
        var pref = new Preference(Guid.NewGuid(), PreferenceKind.Replacement, "jon", "John", "", 3, true);
        Assert.Contains("John", TextRules.Clean("tell jon hi", [pref]).Text);
        Assert.DoesNotContain("Johnson", TextRules.Clean("tell jonson hi", [pref]).Text.Replace("jonson", "x"));
        Assert.Contains("jonson", TextRules.Clean("tell jonson hi", [pref]).Text);
    }

    [Fact]
    public void Strict_record_only_removes_fillers_and_never_touches_ids_numbers_or_case()
    {
        Assert.Equal("ref number 4471 at 7:30 on court 3", TextRules.StrictRecord("um ref number 4471 at 7:30 uh on court 3"));
        Assert.Equal("play 12, foul by white 23", TextRules.StrictRecord("play 12, er foul by white 23"));
    }
}

public class ModePipelineTests
{
    static ModeRequest Req(Rig r, string raw, DictationMode mode, string app = "Editor") =>
        new(raw, mode, new TargetInfo { AppLabel = app }, r.Settings.Current, Guid.NewGuid(), Guid.NewGuid());

    static Rig NewRig(Action<Rig>? configure = null) => new([], configure);

    [Fact]
    public async Task Raw_makes_no_call_and_strict_record_never_calls_the_model()
    {
        var rig = NewRig();
        Assert.Equal(TransformOutcome.Skipped, (await rig.Pipeline.RunAsync(Req(rig, "x y", DictationMode.Raw), default)).Outcome);
        var strict = await rig.Pipeline.RunAsync(Req(rig, "um ref 12 uh", DictationMode.StrictRecord), default);
        Assert.Equal(("ref 12", ProviderId.None), (strict.Text, strict.By));
        Assert.Equal(0, rig.Transform.Calls);
    }

    [Fact]
    public async Task Clean_uses_rules_when_confident_and_the_model_when_it_is_not()
    {
        var rig = NewRig();
        var easy = await rig.Pipeline.RunAsync(Req(rig, "um hello there", DictationMode.Clean), default);
        Assert.Equal(("Hello there.", ProviderId.None), (easy.Text, easy.By));
        Assert.Equal(0, rig.Transform.Calls);
        var hard = await rig.Pipeline.RunAsync(Req(rig, "send it to john no wait mary", DictationMode.Clean), default);
        Assert.Equal(1, rig.Transform.Calls);
        Assert.Equal(ProviderId.Groq, hard.By);
    }

    [Fact]
    public async Task Known_names_are_substituted_by_code_before_the_model_sees_the_text()
    {
        var rig = NewRig(r => r.Glossary.Current = new Glossary([new(GlossaryKind.Tool, "Patch Probe", ["the patcher"], @"C:\tools\patch-probe")]));
        var o = await rig.Pipeline.RunAsync(Req(rig, "run the patcher on it", DictationMode.CopilotChat), default);
        Assert.Equal("run Patch Probe on it", rig.Transform.LastRaw);
        Assert.Contains(rig.Transform.LastContext!.Lines, l => l.Contains(@"C:\tools\patch-probe"));
        Assert.Equal(TransformOutcome.Succeeded, o.Outcome);
    }

    [Fact]
    public async Task A_rewrite_that_drops_a_literal_fails_validation_and_keeps_raw_semantics()
    {
        var rig = NewRig(r => r.Transform.Behavior = (_, _) => Task.FromResult("Run the build."));
        var o = await rig.Pipeline.RunAsync(Req(rig, @"run the build in C:\Work\app with --force", DictationMode.CodexAgent), default);
        Assert.Equal((TransformOutcome.Failed, ReasonCode.TransformValidationFailed), (o.Outcome, o.Reason));
        Assert.Null(o.Text);
    }

    [Fact]
    public async Task A_rewrite_that_invents_a_path_fails_validation()
    {
        var rig = NewRig(r => r.Transform.Behavior = (raw, _) => Task.FromResult(raw + " in src/made/up.cs"));
        var o = await rig.Pipeline.RunAsync(Req(rig, "fix the parser", DictationMode.Tight), default);
        Assert.Equal(ReasonCode.TransformValidationFailed, o.Reason);
    }

    [Fact]
    public async Task Legacy_modes_run_as_their_replacements()
    {
        var rig = NewRig();
        await rig.Pipeline.RunAsync(Req(rig, "write a prompt", DictationMode.PromptBuilder), default);
        Assert.Equal(DictationMode.CodexAgent, rig.Transform.LastMode);
    }

    [Fact]
    public async Task Clipboard_is_read_only_for_modes_that_declare_it_and_masked_before_sending()
    {
        var rig = NewRig(r => r.Clipboard.Text = "error at line 3 token = supersecretvalue");
        await rig.Pipeline.RunAsync(Req(rig, "fix this error", DictationMode.CodexAgent), default);
        Assert.Equal(1, rig.Clipboard.Reads);
        Assert.Contains("error at line 3", rig.Transform.LastContext!.Clipboard);
        Assert.DoesNotContain("supersecretvalue", rig.Transform.LastContext.Clipboard);
        await rig.Pipeline.RunAsync(Req(rig, "chat about it", DictationMode.CopilotChat), default);
        Assert.Equal(1, rig.Clipboard.Reads);
    }

    [Fact]
    public async Task Handoff_gets_a_code_made_date_heading()
    {
        var rig = NewRig();
        var o = await rig.Pipeline.RunAsync(Req(rig, "we decided to ship friday", DictationMode.Handoff), default);
        Assert.StartsWith("Handoff 2026-12-05\n\n", o.Text);
    }

    [Fact]
    public async Task The_local_daily_cap_stops_model_calls_before_the_provider_is_hit()
    {
        var rig = NewRig(r => r.Settings.Current = r.Settings.Current with { Caps = new UsageCaps { TextTokensPerDay = 100 } });
        rig.Meter.RecordText(1, 90, 20, false);
        var o = await rig.Pipeline.RunAsync(Req(rig, "chat about it", DictationMode.CopilotChat), default);
        Assert.Equal(ReasonCode.DailyCapReached, o.Reason);
        Assert.Equal(0, rig.Transform.Calls);
    }

    [Fact]
    public async Task Model_calls_are_metered()
    {
        var rig = NewRig();
        await rig.Pipeline.RunAsync(Req(rig, "chat about it", DictationMode.CopilotChat), default);
        var snap = rig.Meter.Snapshot(new UsageCaps());
        Assert.Equal(1, snap.TextRequests);
        Assert.True(snap.TextTokens > 0);
    }
}

public class ModeCoordinatorTests
{
    static async Task<SessionResult> Run(Rig rig)
    {
        var done = new TaskCompletionSource<SessionResult>();
        rig.Coordinator.SessionEnded += r => done.TrySetResult(r);
        Assert.True((await rig.Coordinator.StartAsync(RecordingStyle.Tap)).Ok);
        return await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_spoken_prefix_selects_the_mode_and_is_kept_out_of_the_content()
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Stt.Default = _ => Task.FromResult("Grocery: milk and eggs")));
        var take = (await Run(rig)).Takes.Single();
        var t = rig.Store.Items.Single();
        Assert.Equal(("milk and eggs", "Grocery: milk and eggs", DictationMode.GroceryList), (t.RawText, t.HeardText, t.Mode));
        Assert.Equal(DictationMode.GroceryList, rig.Transform.LastMode);
        Assert.Equal("Milk and eggs.", rig.Insertion.Inserted.Single().Text);
        Assert.Equal(TakeOutcome.Inserted, take.Outcome);
    }

    [Fact]
    public async Task Strict_record_by_prefix_never_reaches_the_model()
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Stt.Default = _ => Task.FromResult("Strict record: um ref 4471 at 7:30")));
        await Run(rig);
        Assert.Equal(0, rig.Transform.Calls);
        var t = rig.Store.Items.Single();
        Assert.Equal(("ref 4471 at 7:30", ProviderId.None), (t.TransformedText, t.TransformProvider));
    }

    [Fact]
    public async Task Cloud_rate_limit_falls_back_to_offline_and_the_take_survives()
    {
        var rig = new Rig(Rig.OneUtterance(r =>
        {
            r.UseOffline = true;
            r.Stt.Default = _ => throw ProviderErrors.FromHttpStatus(429);
        }));
        var take = (await Run(rig)).Takes.Single();
        Assert.Equal(TakeOutcome.Inserted, take.Outcome);
        Assert.True(take.UsedOfflineFallback);
        Assert.Equal(ProviderId.OfflineWhisper, rig.Store.Items.Single().Provider);
        Assert.Equal(1, rig.Offline.Calls);
        Assert.Contains(rig.Diagnostics.Events, e => e.UsedFallback && e.Reason == ReasonCode.ProviderRateLimited);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(400)]
    public async Task Offline_is_not_used_for_auth_or_request_errors(int status)
    {
        var rig = new Rig(Rig.OneUtterance(r => { r.UseOffline = true; r.Stt.Default = _ => throw ProviderErrors.FromHttpStatus(status); }));
        var take = (await Run(rig)).Takes.Single();
        Assert.Equal(TakeOutcome.Failed, take.Outcome);
        Assert.Equal(0, rig.Offline.Calls);
    }

    [Fact]
    public async Task A_missing_offline_engine_means_the_original_failure_is_reported()
    {
        var rig = new Rig(Rig.OneUtterance(r => { r.UseOffline = true; r.Offline.IsAvailable = false; r.Stt.Default = _ => throw ProviderErrors.FromHttpStatus(503); }));
        var take = (await Run(rig)).Takes.Single();
        Assert.Equal((TakeOutcome.Failed, ReasonCode.ProviderUnavailable), (take.Outcome, take.Reason));
    }

    [Fact]
    public async Task Speech_is_metered_per_take()
    {
        var rig = new Rig(Rig.OneUtterance());
        await Run(rig);
        var s = rig.Meter.Snapshot(new UsageCaps());
        Assert.Equal(1, s.SpeechRequests);
        Assert.InRange(s.AudioSeconds, 1, 2);
    }

    [Fact]
    public async Task The_clipboard_flag_reaches_diagnostics_without_its_content()
    {
        var rig = new Rig(Rig.OneUtterance(r =>
        {
            r.Settings.Current = r.Settings.Current with { Mode = DictationMode.CodexAgent };
            r.Clipboard.Text = "private clipboard words";
        }));
        await Run(rig);
        Assert.Contains(rig.Diagnostics.Events, e => e.ClipboardUsed);
        Assert.DoesNotContain("private clipboard", string.Join("\n", rig.Diagnostics.Events.Select(e => JsonSerializer.Serialize(e))));
    }
}

public class UsageMeterTests
{
    [Fact]
    public void Fractions_warn_early_and_report_the_cap()
    {
        var m = new UsageMeter(new FakeClock());
        var caps = new UsageCaps { TextTokensPerDay = 1000, TextRequestsPerDay = 100, AudioSecondsPerDay = 1000 };
        m.RecordText(1, 500, 100, false);
        Assert.False(m.Snapshot(caps).Warn);
        m.RecordText(1, 200, 50, false);
        var warn = m.Snapshot(caps);
        Assert.True(warn.Warn);
        Assert.False(warn.AtCap);
        Assert.Equal(0.85, warn.TextTokenFraction, 3);
        m.RecordSpeech(1, 1000, true);
        var cap = m.Snapshot(caps);
        Assert.True(cap.AtCap);
        Assert.Equal(1, cap.RateLimitHits);
    }

    [Fact]
    public void A_new_utc_day_starts_from_zero_and_history_is_kept()
    {
        var clock = new FakeClock();
        var m = new UsageMeter(clock);
        m.RecordSpeech(2, 30, false);
        clock.Advance(TimeSpan.FromHours(13));
        Assert.Equal(0, m.Snapshot(new UsageCaps()).SpeechRequests);
        m.RecordSpeech(1, 5, false);
        Assert.Equal(2, m.History.Count);
    }

    [Fact]
    public void Usage_survives_a_restart_and_stores_counts_only()
    {
        using var dir = new TempDir();
        var clock = new FakeClock();
        var store = new JsonUsageStore(dir.File("usage.json"));
        var m = new UsageMeter(clock);
        m.Changed += () => store.Save(m.History);
        m.RecordText(3, 400, 100, false);
        var again = new UsageMeter(clock);
        again.Load(store.Load());
        Assert.Equal(3, again.Snapshot(new UsageCaps()).TextRequests);
        Assert.Equal(500, again.Snapshot(new UsageCaps()).TextTokens);
        Assert.DoesNotContain("text", File.ReadAllText(dir.File("usage.json")).ToLowerInvariant().Replace("textrequests", "").Replace("texttokens", ""));
    }

    [Fact]
    public void Caps_including_the_clipboard_limit_are_adjustable_and_persisted()
    {
        using var dir = new TempDir();
        var file = new ProtectedFile(dir.File("s.dat"), new XorProtector());
        var store = new ProtectedSettingsStore(file);
        store.Update(p => p with { Caps = new UsageCaps { ClipboardTokenCap = 3000, TextTokensPerDay = 150000 }, StandingRules = [new("be brief")] });
        var again = new ProtectedSettingsStore(new ProtectedFile(file.Path, new XorProtector()));
        var dict = ((ISettingsSource)again).Current;
        Assert.Equal((3000, 150000), (dict.Caps.ClipboardTokenCap, dict.Caps.TextTokensPerDay));
        Assert.Equal("be brief", dict.StandingRules.Single().Text);
    }
}

public class GlossaryStoreTests
{
    [Fact]
    public void Generated_json_imports_into_a_protected_file_that_is_not_plaintext()
    {
        using var dir = new TempDir();
        var path = dir.File("glossary.dat");
        var store = new ProtectedGlossaryStore(new ProtectedFile(path, new XorProtector()));
        Assert.Empty(store.Current.Entries);
        int n = store.Import("""[{"Kind":"Tool","Canonical":"Patch Probe","Aliases":["the patcher"],"Path":"C:\\tools\\pp"},{"Kind":"Repo","Canonical":"Observatory","Aliases":[]}]""");
        Assert.Equal(2, n);
        Assert.DoesNotContain("Patch Probe", Encoding.UTF8.GetString(File.ReadAllBytes(path)));
        var again = new ProtectedGlossaryStore(new ProtectedFile(path, new XorProtector()));
        Assert.Equal(GlossaryKind.Tool, again.Current.Entries[0].Kind);
        Assert.Equal(@"C:\tools\pp", again.Current.Entries[0].Path);
    }
}

public class GroqModePromptTests
{
    [Fact]
    public async Task The_request_carries_context_lines_and_clipboard_but_raw_and_strict_modes_make_no_call()
    {
        var h = new StubHandler(_ => Http.Json("""{"choices":[{"finish_reason":"stop","message":{"content":"ok"}}]}"""));
        var p = new GroqTransformProvider(new HttpClient(h), new Settings());
        var pack = new ContextPack(["known: Patch Probe (C:\\x)"], "an error", 10, true, false, false);
        await p.TransformAsync("fix this", DictationMode.CodexAgent, [], pack, default);
        Assert.Contains("known: Patch Probe", h.Bodies.Single());
        Assert.Contains("an error", h.Bodies.Single());
        Assert.Contains("execution-ready", h.Bodies.Single());
        Assert.Equal("text", await p.TransformAsync("text", DictationMode.StrictRecord, [], null, default));
        Assert.Single(h.Requests);
    }

    [Fact]
    public void Shared_base_forbids_inventing_names_and_the_prompts_hold_no_personal_data()
    {
        Assert.Contains("Never invent a path", ModePrompts.SharedBase);
        foreach (var m in ModeCatalog.All.Where(m => m.MapsTo is null && m.Path == ModePath.Model))
            Assert.DoesNotContain("C:\\", ModePrompts.For(m.Mode));
    }
}

public class ExtensionContractTests
{
    [Fact]
    public void Vocabulary_comes_from_the_glossary_and_hints_are_capped_and_distinct()
    {
        var g = new Glossary([new(GlossaryKind.Repo, "alpha", ["al"]), new(GlossaryKind.Tool, "Alpha", []), new(GlossaryKind.Tool, "beta", [])]);
        var terms = new GlossaryVocabularyProvider(new FixedGlossary(g)).Terms();
        Assert.Equal(3, terms.Count);
        Assert.Equal(["alpha", "beta"], GlossaryVocabularyProvider.ToHints(terms));
        Assert.Single(GlossaryVocabularyProvider.ToHints(terms, 1));
    }

    sealed class FixedGlossary(Glossary g) : IGlossarySource { public Glossary Current => g; }

    [Fact]
    public void Pass_through_vad_marks_the_whole_recording_as_speech_and_empty_audio_as_none()
    {
        var vad = new PassThroughVad();
        Assert.Equal(new SpeechSpan(0, 1000), Assert.Single(vad.Detect(new short[16000], 16000)));
        Assert.Empty(vad.Detect(Array.Empty<short>(), 16000));
    }

    [Theory]
    [InlineData(InsertionOutcome.Confirmed, false)]
    [InlineData(InsertionOutcome.Unconfirmed, true)]
    [InlineData(InsertionOutcome.Held, true)]
    [InlineData(InsertionOutcome.Failed, true)]
    public void Transactions_flag_recovery_unless_insertion_was_confirmed(InsertionOutcome outcome, bool recover)
    {
        var tx = new InsertionTransaction(Guid.NewGuid(), new TargetInfo(), "text", InsertionStrategy.ClipboardPaste, outcome, ReasonCode.None, "text");
        Assert.Equal(recover, tx.NeedsRecovery);
        Assert.Equal("hi", TranscriptionResult.FromText("hi").Text);
    }
}
