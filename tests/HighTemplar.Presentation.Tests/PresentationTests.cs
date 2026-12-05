using HighTemplar.Application;
using HighTemplar.Engine;
using HighTemplar.Presentation;
using Xunit;

namespace HighTemplar.Presentation.Tests;

sealed class FakeDictation : IDictationActions
{
    public DictationState State { get; set; } = DictationState.Idle;
    public RecordingStyle? ActiveStyle { get; set; }
    public event Action<DictationState>? StateChanged;
    public event Action<TakeResult>? TakeCompleted;
    public List<string> Calls { get; } = [];
    public Task<Result<Guid>> ToggleAsync() { Calls.Add("toggle"); return Task.FromResult(Result<Guid>.Success(Guid.Empty)); }
    public Task HoldStartAsync() { Calls.Add("holdstart"); return Task.CompletedTask; }
    public Task HoldStopAsync() { Calls.Add("holdstop"); return Task.CompletedTask; }
    public Task CancelAsync() { Calls.Add("cancel"); return Task.CompletedTask; }
    public DictationMode Current = DictationMode.Clean;
    public IReadOnlyList<ModeInfo> ListModes() => ModeCatalog.Visible.Select(m => new ModeInfo(m.Mode, m.Name, m.Tier, m.Slot, m.Prefixes, m.UsesClipboard, m.Mode == Current)).ToList();
    public void SelectMode(DictationMode mode) { Calls.Add("mode:" + mode); Current = mode; }
    public void Raise(DictationState s) { State = s; StateChanged?.Invoke(s); }
    public void Complete(TakeResult t) => TakeCompleted?.Invoke(t);
}

sealed class FakeActions(List<string> log) : ITranscriptActions
{
    public Task<Result<Transcript>> RetransformAsync(Guid id, DictationMode? mode = null) { log.Add("retransform:" + id); return Task.FromResult(Result<Transcript>.Fail(ReasonCode.TransformFailed, "x")); }
    public Task<Result<Transcript>> AssignModeAsync(Guid id, DictationMode mode) { log.Add($"assign:{id}:{mode}"); return Task.FromResult(Result<Transcript>.Fail(ReasonCode.TranscriptNotFound, "x")); }
    public Task<Result<InsertionResult>> CopyAsync(Guid id, bool raw = false) { log.Add("copy:" + id); return Task.FromResult(Result<InsertionResult>.Success(new(InsertionOutcome.CopiedOnly, ReasonCode.None, InsertionStrategy.CopyOnly))); }
    public Task<Result<InsertionResult>> InsertAsync(Guid id, bool raw = false) { log.Add("insert:" + id); return Task.FromResult(Result<InsertionResult>.Success(new(InsertionOutcome.Confirmed, ReasonCode.None, InsertionStrategy.ClipboardPaste))); }
    public Task SelectSlotAsync(int slot) { log.Add("slot:" + slot); return Task.CompletedTask; }
}

sealed class FakeReader(IReadOnlyList<Transcript> items) : ITranscriptReader
{
    public Task<IReadOnlyList<Transcript>> RecentAsync(int count) => Task.FromResult<IReadOnlyList<Transcript>>(items.Take(count).ToList());
    public Task<Transcript?> GetAsync(Guid id) => Task.FromResult(items.FirstOrDefault(t => t.Id == id));
}

sealed class MemSettings : IUiSettingsStore
{
    public UiSettings Current = new();
    public string? SavedKey = "unset";
    public UiSettings Load() => Current;
    public void Save(UiSettings s, string? k) { Current = s with { HasApiKey = k is null ? Current.HasApiKey : k.Length > 0 }; SavedKey = k; }
}

sealed class FakeHost(List<string> log) : IPaletteHost, IDestinationFocus, ICommandCenterHost, ILogsLocator
{
    public void Hide() => log.Add("hide");
    public Task ReturnAsync() { log.Add("focus"); return Task.CompletedTask; }
    public void Show(CommandCenterPage? page = null) => log.Add("center");
    public string LogsFolder => "logs";
    public void Open() => log.Add("logs");
}

sealed class FakeHotkeys : IHotkeyService
{
    public bool Accept = true;
    public HotkeyRegistration Register(string chord) => new(Accept, Accept ? "" : "taken");
    public event Action? TogglePressed, HoldStarted, HoldEnded, PalettePressed;
}

static class Make
{
    public static Transcript T(string raw, int minutesAgo = 0) => new()
    {
        Id = Guid.NewGuid(), TakeId = Guid.NewGuid(), Captured = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo), RawText = raw, TransformedText = raw + "!"
    };

    public static TakeResult Take(TakeOutcome o, ReasonCode r = ReasonCode.None, Transcript? t = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), o, r, t, InsertionOutcome.NotAttempted, InsertionStrategy.None, 0, 0);
}

public class PresentationTests
{
    [Fact]
    public void Reason_text_covers_every_enum_value()
    {
        foreach (var code in Enum.GetValues<ReasonCode>())
        {
            if (code == ReasonCode.None) continue;
            string text = ReasonText.Describe(code);
            Assert.False(string.IsNullOrWhiteSpace(text), code.ToString());
            Assert.DoesNotContain("Unexpected", text);
            Assert.False(string.IsNullOrWhiteSpace(ReasonText.Short(code)));
        }
    }

    [Theory]
    [InlineData(DictationState.Idle, HudKind.Idle)]
    [InlineData(DictationState.Arming, HudKind.Arming)]
    [InlineData(DictationState.Listening, HudKind.Listening)]
    [InlineData(DictationState.Segmenting, HudKind.Processing)]
    [InlineData(DictationState.Transcribing, HudKind.Processing)]
    [InlineData(DictationState.Transforming, HudKind.Processing)]
    [InlineData(DictationState.Inserting, HudKind.Processing)]
    [InlineData(DictationState.Failed, HudKind.Failed)]
    public void Hud_maps_states(DictationState s, HudKind kind) => Assert.Equal(kind, HudMapper.Map(s).Kind);

    [Fact]
    public void Hud_completed_maps_by_take_outcome_and_never_shows_transcript_text()
    {
        var t = Make.T("secret words here");
        var inserted = HudMapper.Map(DictationState.Completed, Make.Take(TakeOutcome.Inserted, t: t));
        Assert.Equal(HudKind.Inserted, inserted.Kind);
        var held = HudMapper.Map(DictationState.Completed, Make.Take(TakeOutcome.Held, t: t));
        Assert.Equal(HudKind.Transformed, held.Kind);
        foreach (var m in new[] { inserted, held, HudMapper.Map(DictationState.Failed, Make.Take(TakeOutcome.Failed, ReasonCode.ProviderAuth, t)) })
        {
            Assert.DoesNotContain("secret", m.Text);
            Assert.DoesNotContain("secret", m.AutomationName);
            Assert.NotEmpty(m.Glyph);
        }
        Assert.Equal("Key rejected", HudMapper.Map(DictationState.Failed, Make.Take(TakeOutcome.Failed, ReasonCode.ProviderAuth)).Text);
    }

    [Fact]
    public void Hud_view_model_shows_dismisses_and_reshows_on_next_state()
    {
        var d = new FakeDictation();
        var hud = new HudViewModel(d, new ImmediateUiThread());
        Assert.False(hud.IsVisible);
        d.Raise(DictationState.Listening);
        Assert.True(hud.IsVisible);
        Assert.Equal(HudKind.Listening, hud.Model.Kind);
        hud.Dismiss();
        Assert.False(hud.IsVisible);
        d.Raise(DictationState.Transcribing);
        Assert.True(hud.IsVisible);
        d.Complete(Make.Take(TakeOutcome.Inserted));
        d.Raise(DictationState.Completed);
        Assert.Equal(HudKind.Inserted, hud.Model.Kind);
        hud.AutoHide();
        Assert.False(hud.IsVisible);
    }

    [Fact]
    public async Task Recent_list_caps_at_three()
    {
        var reader = new FakeReader(Enumerable.Range(0, 7).Select(i => Make.T("t" + i, i)).ToList());
        var recent = new RecentViewModel(reader, new FakeActions([]), new FakeDictation(), new ImmediateUiThread());
        await recent.RefreshAsync();
        Assert.Equal(3, recent.Cards.Count);
        Assert.Equal([1, 2, 3], recent.Cards.Select(c => c.Slot));
    }

    static (PaletteViewModel vm, List<string> log, FakeDictation d, List<Transcript> items) Palette()
    {
        var log = new List<string>();
        var items = Enumerable.Range(0, 3).Select(i => Make.T("t" + i, i)).ToList();
        var d = new FakeDictation();
        var actions = new FakeActions(log);
        var host = new FakeHost(log);
        var recent = new RecentViewModel(new FakeReader(items), actions, d, new ImmediateUiThread());
        return (new PaletteViewModel(d, recent, actions, host, host, host, host, new MemSettings()), log, d, items);
    }

    [Fact]
    public async Task Palette_lists_catalog_modes_not_hard_coded()
    {
        var (vm, _, _, _) = Palette();
        await vm.OpenAsync();
        var modes = vm.Items.Where(i => i.Action == PaletteAction.SelectMode).Select(i => i.Mode).ToList();
        Assert.Equal(ModeCatalog.Visible.Select(m => (DictationMode?)m.Mode), modes);
    }

    [Fact]
    public async Task Palette_commands_call_the_right_use_cases()
    {
        var (vm, log, d, items) = Palette();
        await vm.OpenAsync();
        await vm.PickSlotAsync(2);
        await vm.CopySelectedAsync();
        await vm.RetransformSelectedAsync();
        await vm.InsertSelectedAsync();
        Assert.Contains("slot:2", log);
        Assert.Contains("copy:" + items[1].Id, log);
        Assert.Contains("retransform:" + items[1].Id, log);
        Assert.Contains("insert:" + items[1].Id, log);

        await vm.ExecuteAsync(vm.Items.First(i => i.Action == PaletteAction.SelectMode && i.Mode == DictationMode.Handoff));
        Assert.Contains("mode:Handoff", d.Calls);
        await vm.ToggleRecordAsync();
        Assert.Contains("toggle", d.Calls);
    }

    [Fact]
    public async Task Palette_insert_hides_and_returns_focus_before_inserting()
    {
        var (vm, log, _, items) = Palette();
        await vm.OpenAsync();
        log.Clear();
        await vm.InsertSelectedAsync();
        Assert.Equal(["hide", "focus", "insert:" + items[0].Id], log);
    }

    [Fact]
    public async Task Palette_open_and_logs_items()
    {
        var (vm, log, _, _) = Palette();
        await vm.OpenAsync();
        await vm.ExecuteAsync(vm.Items.First(i => i.Action == PaletteAction.OpenLogs));
        await vm.ExecuteAsync(vm.Items.First(i => i.Action == PaletteAction.OpenCommandCenter));
        Assert.Contains("logs", log);
        Assert.Contains("center", log);
    }

    [Fact]
    public async Task Palette_slot_beyond_list_selects_nothing()
    {
        var (vm, log, _, _) = Palette();
        await vm.OpenAsync();
        await vm.PickSlotAsync(9);
        Assert.DoesNotContain("slot:9", log);
    }

    [Fact]
    public void Settings_validate_hotkey_and_keep_key_write_only()
    {
        var store = new MemSettings();
        var hk = new FakeHotkeys { Accept = false };
        var vm = new SettingsViewModel(store, new Mics(), hk);
        vm.NewApiKey = "k-123";
        vm.Save();
        Assert.Equal("unset", store.SavedKey);
        Assert.Contains("taken", vm.Status);
        hk.Accept = true;
        vm.Save();
        Assert.Equal("k-123", store.SavedKey);
        Assert.True(vm.HasApiKey);
        Assert.Equal("", vm.NewApiKey);
        vm.RemoveKey();
        Assert.False(vm.HasApiKey);
    }

    sealed class Mics : IMicrophoneCatalog { public IReadOnlyList<string> Devices() => ["Default"]; }

    [Fact]
    public async Task Deep_links_route_to_history_and_diagnostics()
    {
        var log = new List<string>();
        var items = new List<Transcript> { Make.T("a"), Make.T("b") };
        var actions = new FakeActions(log);
        var d = new FakeDictation();
        var ui = new ImmediateUiThread();
        var store = new MemSettings();
        var reader = new FakeReader(items);
        var recent = new RecentViewModel(reader, actions, d, ui);
        var history = new HistoryViewModel(reader, actions);
        var session = new SessionViewModel(d, reader, actions, new Probe(), store, ui);
        var settings = new SettingsViewModel(store, new Mics(), new FakeHotkeys());
        var diag = new DiagnosticsViewModel(new EmptyDiag(), new FakeHost(log));
        var router = new DeepLinkRouter();
        var shell = new ShellViewModel(recent, history, session, settings, diag, router);
        router.ShowTranscript(items[1].Id);
        await Task.Delay(50);
        Assert.Equal(CommandCenterPage.History, shell.Page);
        Assert.Equal(items[1].Id, history.Selected?.Id);
        router.ShowDiagnostics();
        await Task.Delay(50);
        Assert.Equal(CommandCenterPage.Diagnostics, shell.Page);
    }

    sealed class Probe : ITargetProbe { public Task<TargetInfo> CurrentAsync() => Task.FromResult(new TargetInfo { AppLabel = "Notepad", ProcessName = "notepad" }); }
    sealed class EmptyDiag : IDiagnosticsReader { public IReadOnlyList<DiagnosticEvent> Recent(int count) => []; }

    [Fact]
    public async Task Session_shows_target_compatibility_and_failure_text()
    {
        var items = new List<Transcript> { Make.T("hello") with { Transform = TransformOutcome.Failed, TransformReason = ReasonCode.TransformFailed } };
        var d = new FakeDictation();
        var vm = new SessionViewModel(d, new FakeReader(items), new FakeActions([]), new Probe(), new MemSettings(), new ImmediateUiThread());
        await vm.RefreshAsync();
        Assert.Equal("Notepad", vm.TargetText);
        Assert.Contains("paste", vm.CompatibilityText);
        Assert.Equal("hello", vm.RawText);
        Assert.Contains("rewrite failed", vm.FailureText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Diagnostics_reader_parses_log_lines_from_a_temp_dir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ht-diag-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "diagnostics-20261205.jsonl"),
                "{\"Timestamp\":\"2026-12-05T10:00:00+00:00\",\"Kind\":\"StateChanged\",\"FromState\":\"Idle\",\"ToState\":\"Arming\",\"Reason\":\"None\"}\nnot json\n");
            var rows = new JsonLinesDiagnosticsReader(dir).Recent(10);
            var e = Assert.Single(rows);
            Assert.Equal(DictationState.Arming, e.ToState);
            Assert.Contains("Idle to Arming", DiagnosticsViewModel.ToRow(e).Detail);
        }
        finally { Directory.Delete(dir, true); }
    }
}
