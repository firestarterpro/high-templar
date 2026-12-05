using HighTemplar.Engine;

namespace HighTemplar.Tests;

public class ContextLayerTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    static ProjectCatalogSnapshot Snap() => new(1, T0,
    [
        new("p1", "High Templar", ["psionic storm", "the dictation app"], ["firestarterpro/high-templar"], ["whisper", "dictation"], ["code"], "Voice dictation for Windows."),
        new("p2", "Oracle", ["skills marketplace"], ["firestarterpro/oracle"], ["plugins"], ["chrome"]),
    ]);

    static ProjectRecognizer Rec(TimeSpan? sticky = null) => new(new StaticProjectCatalog(Snap()), sticky);

    [Fact]
    public void Spoken_name_beats_app()
    {
        var m = Rec().Recognize("update high templar tests", "chrome", T0);
        Assert.Equal("p1", m.Project!.Id);
        Assert.Equal(ProjectMatchKind.Name, m.Kind);
    }

    [Fact]
    public void Alias_repo_and_topic_resolve_in_that_order()
    {
        Assert.Equal(ProjectMatchKind.Alias, Rec().Recognize("open the psionic storm settings", "", T0).Kind);
        Assert.Equal(ProjectMatchKind.Topic, Rec().Recognize("check the whisper model", "", T0).Kind);
    }

    [Fact]
    public void App_alone_is_weak_and_previous_project_sticks_then_expires()
    {
        var r = Rec(TimeSpan.FromMinutes(5));
        r.Recognize("high templar", "", T0);
        var follow = r.Recognize("fix the typo", "chrome", T0.AddMinutes(2));
        Assert.Equal(ProjectMatchKind.Sticky, follow.Kind);
        Assert.Equal("p1", follow.Project!.Id);
        var later = r.Recognize("fix the typo", "chrome", T0.AddMinutes(30));
        Assert.Equal(ProjectMatchKind.App, later.Kind);
        Assert.Equal("p2", later.Project!.Id);
        Assert.True(later.Confidence < 0.5);
    }

    [Fact]
    public void Unknown_speech_finds_nothing()
    {
        Assert.False(Rec().Recognize("buy milk", "notepad", T0).Found);
    }

    [Fact]
    public void Snapshot_round_trips_and_bad_input_is_empty_not_a_crash()
    {
        var (s, reason) = ProjectCatalogSnapshot.Parse(Snap().ToJson());
        Assert.Equal(ReasonCode.None, reason);
        Assert.Equal(2, s.Projects.Count);
        Assert.Equal(ReasonCode.InvalidSettings, ProjectCatalogSnapshot.Parse("{not json").Reason);
        Assert.Equal(ReasonCode.InvalidSettings, ProjectCatalogSnapshot.Parse("""{"version":99,"projects":[]}""").Reason);
        Assert.Empty(ProjectCatalogSnapshot.Parse("").Snapshot.Projects);
    }

    [Fact]
    public void Catalog_vocabulary_lists_names_and_repo_names_and_composite_dedupes()
    {
        var cat = new StaticProjectCatalog(Snap());
        var terms = new CatalogVocabularyProvider(cat).Terms();
        Assert.Contains(terms, t => t.Canonical == "High Templar" && t.Aliases.Contains("psionic storm"));
        Assert.Contains(terms, t => t.Canonical == "high-templar");
        var comp = new CompositeVocabularyProvider(new CatalogVocabularyProvider(cat), new CatalogVocabularyProvider(cat));
        Assert.Equal(3, comp.Terms().Count); // "Oracle" and the repo name "oracle" collapse
        Assert.Single(new CatalogVocabularyProvider(cat).Terms("p2"), t => t.Canonical == "Oracle");
    }

    [Fact]
    public async Task Storage_index_source_returns_project_facts_only_for_a_recognized_project()
    {
        var src = new StorageIndexContextSource(new StaticProjectCatalog(Snap()));
        var none = await src.RetrieveAsync(new("x", ProjectMatch.None, DictationMode.Coding, 500), default);
        Assert.Empty(none);
        var m = Rec().Recognize("high templar", "", T0);
        var items = await src.RetrieveAsync(new("x", m, DictationMode.Coding, 500), default);
        Assert.Contains(items, i => i.Kind == ContextKind.ProjectSummary && i.Text.Contains("Voice dictation"));
        Assert.Contains(items, i => i.Text == "repo: firestarterpro/high-templar");
    }

    [Theory]
    [InlineData("research the rate limits on github and reddit", ResearchSources.GitHub | ResearchSources.Reddit)]
    [InlineData("look up the official docs for this", ResearchSources.OfficialWeb)]
    [InlineData("research this using everything", ResearchSources.GitHub | ResearchSources.YouTube | ResearchSources.Reddit | ResearchSources.OfficialWeb)]
    [InlineData("check youtube videos about it", ResearchSources.YouTube)]
    [InlineData("write a function that sorts a list", ResearchSources.None)]
    [InlineData("research my feelings", ResearchSources.None)]
    public void Research_phrases_map_to_sources(string spoken, ResearchSources expected) =>
        Assert.Equal(expected, ResearchPhraseDetector.Detect(spoken));

    [Fact]
    public void Presets_cover_single_sources_combinations_and_synthesize_unlisted_sets()
    {
        Assert.Equal("github", ResearchPresets.For(ResearchSources.GitHub).Id);
        Assert.Equal("code", ResearchPresets.For(ResearchSources.GitHub | ResearchSources.OfficialWeb).Id);
        var custom = ResearchPresets.For(ResearchSources.GitHub | ResearchSources.Reddit);
        Assert.StartsWith("custom:", custom.Id);
        Assert.Contains("GitHub", custom.Label);
        Assert.Contains("Reddit", custom.Label);
        Assert.Equal(ResearchPresets.None, ResearchPresets.For(ResearchSources.None));
    }

    sealed class FakeResearch(ResearchSources cover, ResearchSources unavailable = ResearchSources.None, bool throws = false) : IResearchSource
    {
        public string Name => "fake";
        public RetrievalOwner Owner => RetrievalOwner.Local;
        public ResearchSources Coverage => cover;
        public Task<ResearchResult> ResearchAsync(ResearchRequest r, CancellationToken ct)
        {
            if (throws) throw new InvalidOperationException("boom");
            var f = Enum.GetValues<ResearchSources>().Where(s => s != 0 && r.Sources.HasFlag(s) && !unavailable.HasFlag(s))
                .Select(s => new ResearchFinding(s, $"t-{s}", "https://example.test/" + s, "s")).ToList();
            return Task.FromResult(new ResearchResult(f, unavailable, ReasonCode.None));
        }
    }

    [Fact]
    public async Task Router_sends_each_source_to_its_retriever_and_reports_the_rest_unavailable()
    {
        var router = new ResearchRouter([new FakeResearch(ResearchSources.GitHub), new FakeResearch(ResearchSources.OfficialWeb, throws: true)]);
        var res = await router.RunAsync(new("t", ResearchSources.GitHub | ResearchSources.OfficialWeb | ResearchSources.Reddit, ProjectMatch.None), default);
        Assert.Single(res.Findings);
        Assert.Equal(ResearchSources.OfficialWeb | ResearchSources.Reddit, res.Unavailable);
        Assert.Equal(ReasonCode.ResearchUnavailable, res.Reason);
        Assert.Equal(ResearchSources.GitHub | ResearchSources.OfficialWeb, router.Available);
    }

    [Fact]
    public async Task Default_no_research_source_is_unavailable_not_empty_success()
    {
        var res = await new ResearchRouter([new NoResearchSource()]).RunAsync(new("t", ResearchSources.Reddit, ProjectMatch.None), default);
        Assert.Equal(ResearchSources.Reddit, res.Unavailable);
    }

    static PromptRequest Req(string spoken = "fix the retry bug", TargetInfo? dest = null, ResearchPreset? preset = null,
        IReadOnlyList<ContextItem>? ctx = null, ResearchResult? research = null, int budget = 1500) =>
        new(spoken, PromptTarget.Coding, Rec().Recognize("high templar", "", T0), preset ?? ResearchPresets.None,
            ctx ?? [new(ContextKind.ProjectSummary, "High Templar: dictation", "storage-index", 10)], research, dest ?? new TargetInfo(), budget);

    [Fact]
    public void Prompt_keeps_the_spoken_request_verbatim_and_adds_project_and_context()
    {
        var p = RulePromptBuilder.Build(Req("fix the retry bug in src/Engine/RetryPolicy.cs"));
        Assert.Contains("fix the retry bug in src/Engine/RetryPolicy.cs", p.Text);
        Assert.Contains("## Project", p.Text);
        Assert.Contains("(storage-index) High Templar: dictation", p.Text);
        Assert.False(p.ContextWithheld);
        Assert.Equal(["task", "role", "project", "context"], p.SectionsIncluded);
    }

    [Fact]
    public void Prompt_withholds_project_and_context_for_protected_destinations()
    {
        var p = RulePromptBuilder.Build(Req(dest: new TargetInfo { IsProtectedField = true }));
        Assert.True(p.ContextWithheld);
        Assert.DoesNotContain("High Templar", p.Text);
        Assert.DoesNotContain("## Context", p.Text);
    }

    [Fact]
    public void Prompt_masks_clipboard_secrets_and_cuts_to_budget()
    {
        string key = "gsk_" + new string('a', 30);
        var p = RulePromptBuilder.Build(Req(ctx: [new(ContextKind.Clipboard, "token " + key, "clipboard", 1)]));
        Assert.DoesNotContain(key, p.Text);
        Assert.Contains("[REDACTED]", p.Text);

        var big = Enumerable.Range(0, 200).Select(i => new ContextItem(ContextKind.Topic, new string('x', 100) + i, "s", 0)).ToList();
        var cut = RulePromptBuilder.Build(Req(ctx: big, budget: 400));
        Assert.Contains(cut.Warnings, w => w.Contains("budget"));
        Assert.True(cut.EstimatedTokens < 700);
    }

    [Fact]
    public void Prompt_states_when_research_was_not_run_and_what_could_not_be_retrieved()
    {
        var notRun = RulePromptBuilder.Build(Req(preset: ResearchPresets.GitHub));
        Assert.Contains("No research was retrieved", notRun.Text);
        Assert.False(notRun.ResearchRun);

        var partial = new ResearchResult([new(ResearchSources.GitHub, "Issue 12", "https://example.test/12", "retry loop")], ResearchSources.Reddit, ReasonCode.ResearchUnavailable);
        var p = RulePromptBuilder.Build(Req(preset: ResearchPresets.For(ResearchSources.GitHub | ResearchSources.Reddit), research: partial));
        Assert.True(p.ResearchRun);
        Assert.Contains("Issue 12", p.Text);
        Assert.Contains("Not retrieved", p.Text);
    }

    [Fact]
    public async Task Credentials_chain_falls_through_and_never_prints_the_value()
    {
        var env = new EnvironmentCredentialProvider("T_", n => n == "T_GEMINI_KEY" ? "secret-value" : null);
        var chain = new CredentialChain([new EnvironmentCredentialProvider("X_", _ => null), env]);
        var ok = await chain.GetAsync("gemini-key", default);
        Assert.True(ok.Found);
        Assert.Equal("secret-value", ok.Reveal());
        Assert.DoesNotContain("secret-value", ok.ToString());
        var missing = await chain.GetAsync("nope", default);
        Assert.False(missing.Found);
        Assert.Equal(ReasonCode.CredentialUnavailable, missing.Reason);
        Assert.Throws<InvalidOperationException>(() => missing.Reveal());
    }

    sealed class Capture : IUsageReporter { public List<UsageEvent> Seen = []; public void Report(UsageEvent u) => Seen.Add(u); }
    sealed class Boom : IUsageReporter { public void Report(UsageEvent u) => throw new IOException(); }

    [Fact]
    public void Usage_reporter_updates_the_meter_and_survives_a_failing_downstream()
    {
        var clock = new FakeClock();
        var meter = new UsageMeter(clock);
        var cap = new Capture();
        var rep = new MeteringUsageReporter(meter, new CompositeUsageReporter(new Boom(), cap));
        rep.Report(new(clock.UtcNow, "groq", "transcribe", 0, 0, 12.5, 0m, false, false));
        rep.Report(new(clock.UtcNow, "groq", "rewrite", 100, 50, 0, 0m, false, true));
        var snap = meter.Snapshot(new());
        Assert.Equal(12.5, snap.AudioSeconds);
        Assert.Equal(150, snap.TextTokens);
        Assert.Equal(1, snap.RateLimitHits);
        Assert.Equal(2, cap.Seen.Count);
    }

    sealed class Upper : ITransformProvider
    {
        public Func<string, string> F = s => s.ToUpperInvariant();
        public ProviderId Id => ProviderId.Groq;
        public Task<string> TransformAsync(string raw, DictationMode mode, IReadOnlyList<string> hints, ContextPack? context, CancellationToken ct) => Task.FromResult(F(raw));
    }

    static ChunkEditRequest Edit(string src = "set the timeout to thirty seconds", string instr = "make it formal") =>
        new(new(Guid.NewGuid(), "v1", "c1"), src, instr);

    [Fact]
    public async Task Chunk_edit_makes_a_derived_version_with_provenance()
    {
        var ed = new TransformChunkEditor(new Upper { F = _ => "Set the timeout to thirty seconds." }, new FakeClock());
        var req = Edit();
        var r = await ed.EditAsync(req, new TargetInfo(), default);
        Assert.True(r.Ok);
        Assert.Equal(req.Chunk, r.Version!.Source);
        Assert.Equal("Set the timeout to thirty seconds.", r.Version.Text);
        Assert.NotEqual(req.SourceText, r.Version.Text);
    }

    [Fact]
    public async Task Chunk_edit_refuses_protected_targets_oversize_selections_and_invented_paths()
    {
        var ed = new TransformChunkEditor(new Upper(), new FakeClock());
        Assert.Equal(ReasonCode.TargetProtectedField, (await ed.EditAsync(Edit(), new TargetInfo { IsProtectedField = true }, default)).Reason);
        Assert.Equal(ReasonCode.InvalidSettings, (await ed.EditAsync(Edit(new string('a', 70_000)), new TargetInfo(), default)).Reason);
        Assert.Equal(ReasonCode.EmptyTranscript, (await ed.EditAsync(Edit(instr: "  "), new TargetInfo(), default)).Reason);
        var invent = new TransformChunkEditor(new Upper { F = _ => "see C:\\secret\\file.txt" }, new FakeClock());
        Assert.Equal(ReasonCode.TransformValidationFailed, (await invent.EditAsync(Edit(), new TargetInfo(), default)).Reason);
        var bad = new TransformChunkEditor(new Upper { F = _ => "..." }, new FakeClock());
        Assert.Equal(ReasonCode.TransformFailed, (await bad.EditAsync(Edit(), new TargetInfo(), default)).Reason);
    }

    [Fact]
    public async Task Default_chunk_editor_reports_not_configured()
    {
        Assert.Equal(ReasonCode.ProviderNotConfigured, (await new UnavailableChunkEditor().EditAsync(Edit(), new TargetInfo(), default)).Reason);
    }
}
