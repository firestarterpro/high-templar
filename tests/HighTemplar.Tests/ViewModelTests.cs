using HighTemplar.Application;
using HighTemplar.Engine;
using HighTemplar.ViewModels;
using Xunit;

namespace HighTemplar.Tests;

public class ViewModelTests
{
    sealed class FakeDictation : IDictationControl
    {
        public DictationState State { get; set; } = DictationState.Idle;
        public DictationMode Current = DictationMode.Clean;
        public int Toggles, Cancels;
        public IReadOnlyList<ModeInfo> ListModes() =>
        [
            new(DictationMode.Raw, "Raw", ModeTier.Core, 1, [], false, Current == DictationMode.Raw),
            new(DictationMode.Clean, "Clean", ModeTier.Core, 2, [], false, Current == DictationMode.Clean),
            new(DictationMode.CodexAgent, "Codex / Agent", ModeTier.Core, 3, [], true, Current == DictationMode.CodexAgent),
        ];
        public void SelectMode(DictationMode mode) => Current = mode;
        public Task ToggleAsync() { Toggles++; State = State == DictationState.Idle ? DictationState.Listening : DictationState.Idle; return Task.CompletedTask; }
        public Task CancelAsync() { Cancels++; State = DictationState.Idle; return Task.CompletedTask; }
    }

    sealed class FakeTakes : ITakeActions
    {
        public List<string> Calls = [];
        public Task<IReadOnlyList<TranscriptSummary>> ListAsync() => Task.FromResult<IReadOnlyList<TranscriptSummary>>(
            [new(Guid.NewGuid(), DateTimeOffset.UtcNow, DictationMode.Clean, TransformOutcome.Succeeded, InsertionOutcome.Confirmed, 1)]);
        public Task<string> CopyAsync(Guid id, bool raw) { Calls.Add("copy" + (raw ? "-raw" : "")); return Task.FromResult("Copied"); }
        public Task<string> InsertAsync(Guid id, bool raw) { Calls.Add("insert"); return Task.FromResult("Insertion unconfirmed"); }
    }

    sealed class Settings : ISettingsSource { public DictationSettings Current { get; set; } = new(); }

    sealed class Meter(UsageSnapshot s) : IUsageMeter
    {
        public void RecordSpeech(int r, double a, bool l) { }
        public void RecordText(int r, long i, long o, bool l) { }
        public UsageSnapshot Snapshot(UsageCaps caps) => s;
    }

    static CommandCenterViewModel Make(out FakeDictation d, out FakeTakes t, UsageSnapshot? snap = null)
    {
        d = new(); t = new();
        return new(d, t, new Meter(snap ?? new(default, 0, 0, 0, 0, 0, 0, 0, 0, false, false)), new Settings());
    }

    [Fact]
    public async Task Refresh_loads_modes_takes_and_the_current_mode()
    {
        var vm = Make(out _, out _);
        await vm.RefreshAsync();
        Assert.Equal(3, vm.Modes.Count);
        Assert.Single(vm.Takes);
        Assert.Equal(DictationMode.Clean, vm.CurrentMode!.Mode);
    }

    [Fact]
    public async Task Selecting_a_mode_updates_the_current_mode_and_status()
    {
        var vm = Make(out var d, out _);
        await vm.SelectModeAsync(DictationMode.CodexAgent);
        Assert.Equal(DictationMode.CodexAgent, d.Current);
        Assert.Equal("Mode: Codex / Agent", vm.Status);
    }

    [Fact]
    public async Task Toggle_drives_the_hud_state_and_label()
    {
        var vm = Make(out var d, out _);
        var changed = new List<string>();
        vm.Hud.PropertyChanged += (_, e) => changed.Add(e.PropertyName!);
        await vm.ToggleAsync();
        Assert.Equal(1, d.Toggles);
        Assert.True(vm.Hud.IsVisible);
        Assert.Equal("Listening", vm.Hud.Label);
        Assert.Contains("Label", changed);
        await vm.CancelAsync();
        Assert.False(vm.Hud.IsVisible);
        Assert.Equal("Cancelled", vm.Status);
    }

    [Fact]
    public async Task Take_actions_report_their_outcome_in_the_status()
    {
        var vm = Make(out _, out var t);
        await vm.CopyTakeAsync(Guid.NewGuid(), raw: true);
        Assert.Equal("Copied", vm.Status);
        await vm.InsertTakeAsync(Guid.NewGuid());
        Assert.Equal("Insertion unconfirmed", vm.Status);
        Assert.Equal(["copy-raw", "insert"], t.Calls);
    }

    [Fact]
    public async Task Usage_meter_shows_percentages_and_the_cap_message()
    {
        var snap = new UsageSnapshot(default, 5, 100, 20, 50000, 0, 0.5, 0.25, 0.2, false, false);
        var vm = Make(out _, out _, snap);
        await vm.RefreshAsync();
        Assert.Equal(50, vm.Usage.AudioPercent);
        Assert.Equal(25, vm.Usage.TextTokenPercent);
        Assert.Equal("Within today's caps", vm.Usage.Summary);

        var capped = Make(out _, out _, snap with { AtCap = true, Warn = true });
        await capped.RefreshAsync();
        Assert.Contains("cap reached", capped.Usage.Summary);
    }

    [Fact]
    public void Palette_filters_modes_and_actions_and_lists_everything_for_an_empty_query()
    {
        var p = new PaletteViewModel(new FakeDictation());
        Assert.Equal(10, p.Search("").Count);
        var codex = Assert.Single(p.Search("codex"));
        Assert.Equal(DictationMode.CodexAgent, codex.Mode);
        Assert.Equal(2, p.Search("last take").Count);
        Assert.Empty(p.Search("zzzz"));
    }
}

public class SettingsAndRecoveryTests
{
    sealed class Editor : ISettingsEditor
    {
        public EditableSettings Stored = new(new UsageCaps(), RecordingStyle.Tap, ClipboardPolicy.KeepDictatedText, false, true, true);
        public int Saves;
        public EditableSettings Load() => Stored;
        public void Save(EditableSettings s) { Stored = s; Saves++; }
    }

    [Fact]
    public void Caps_load_edit_and_save()
    {
        var e = new Editor(); var vm = new SettingsViewModel(e);
        vm.Load();
        Assert.Equal(200_000, vm.TextTokensPerDay);
        Assert.Equal(80, vm.WarnPercent);
        vm.TextTokensPerDay = 50_000; vm.AudioSecondsPerDay = 3_600; vm.WarnPercent = 90; vm.Style = RecordingStyle.Hold;
        Assert.True(vm.Save());
        Assert.Equal(50_000, e.Stored.Caps.TextTokensPerDay);
        Assert.Equal(0.9, e.Stored.Caps.WarnFraction, 3);
        Assert.Equal(RecordingStyle.Hold, e.Stored.Style);
    }

    [Fact]
    public void Saving_settings_keeps_the_provider_limit_fields_the_page_does_not_edit()
    {
        var e = new Editor();
        e.Stored = e.Stored with { Caps = new UsageCaps { SpeechRequestsPerMinute = 7, SpeechRequestsPerDay = 123, SpeechAudioSecondsPerHour = 456, TextRequestsPerMinute = 9, TextTokensPerMinute = 789 } };
        var vm = new SettingsViewModel(e);
        vm.Load();
        vm.TextTokensPerDay = 60_000;
        Assert.True(vm.Save());
        Assert.Equal(60_000, e.Stored.Caps.TextTokensPerDay);
        Assert.Equal(7, e.Stored.Caps.SpeechRequestsPerMinute);
        Assert.Equal(123, e.Stored.Caps.SpeechRequestsPerDay);
        Assert.Equal(456, e.Stored.Caps.SpeechAudioSecondsPerHour);
        Assert.Equal(9, e.Stored.Caps.TextRequestsPerMinute);
        Assert.Equal(789, e.Stored.Caps.TextTokensPerMinute);
    }

    [Fact]
    public void Out_of_range_caps_are_refused_not_clamped()
    {
        var e = new Editor(); var vm = new SettingsViewModel(e);
        vm.Load();
        vm.TextRequestsPerDay = 5; vm.ClipboardTokenCap = 999_999;
        Assert.False(vm.Save());
        Assert.Equal(0, e.Saves);
        Assert.Equal(2, vm.Errors.Count);
    }

    [Fact]
    public void Reset_restores_the_default_caps()
    {
        var vm = new SettingsViewModel(new Editor());
        vm.Load(); vm.TextTokensPerDay = 5_000;
        vm.ResetCapsToDefaults();
        Assert.Equal(new UsageCaps().TextTokensPerDay, vm.TextTokensPerDay);
    }

    sealed class Takes(params InsertionOutcome[] outcomes) : ITakeActions
    {
        public List<string> Calls = [];
        public Task<IReadOnlyList<TranscriptSummary>> ListAsync() => Task.FromResult<IReadOnlyList<TranscriptSummary>>(
            outcomes.Select((o, i) => new TranscriptSummary(Guid.NewGuid(), DateTimeOffset.UtcNow, DictationMode.Clean, TransformOutcome.Succeeded, o, i + 1)).ToList());
        public Task<string> CopyAsync(Guid id, bool raw) { Calls.Add("copy"); return Task.FromResult("Copied"); }
        public Task<string> InsertAsync(Guid id, bool raw) { Calls.Add("insert"); return Task.FromResult("Inserted"); }
    }

    [Fact]
    public async Task Recovery_lists_only_takes_that_are_not_confirmed()
    {
        var vm = new RecoveryViewModel(new Takes(InsertionOutcome.Confirmed, InsertionOutcome.Held, InsertionOutcome.Unconfirmed));
        await vm.RefreshAsync();
        Assert.Equal(2, vm.Items.Count);
        Assert.DoesNotContain(vm.Items, i => i.Outcome == InsertionOutcome.Confirmed);
        Assert.Contains("2 take", vm.Message);
    }

    [Fact]
    public async Task Recovery_says_so_when_there_is_nothing_to_recover()
    {
        var vm = new RecoveryViewModel(new Takes(InsertionOutcome.Confirmed));
        await vm.RefreshAsync();
        Assert.Empty(vm.Items);
        Assert.StartsWith("Nothing to recover", vm.Message);
    }

    sealed class Dictation(DictationState s) : IDictationControl
    {
        public DictationState State { get; } = s;
        public DictationMode Selected;
        public int Toggles;
        public IReadOnlyList<ModeInfo> ListModes() => [new(DictationMode.Raw, "Raw", ModeTier.Core, 1, [], false, false)];
        public void SelectMode(DictationMode m) => Selected = m;
        public Task ToggleAsync() { Toggles++; return Task.CompletedTask; }
        public Task CancelAsync() => Task.CompletedTask;
    }

    [Fact]
    public void Tray_menu_follows_the_dictation_state_and_close_goes_to_tray_until_quit()
    {
        var idle = new TrayViewModel(new Dictation(DictationState.Idle));
        Assert.Equal("Start dictation", idle.BuildMenu()[0].Title);
        Assert.False(idle.BuildMenu().First(i => i.Command == "cancel").Enabled);
        var busy = new TrayViewModel(new Dictation(DictationState.Listening));
        Assert.Equal("Stop dictation", busy.BuildMenu()[0].Title);
        Assert.True(busy.BuildMenu().First(i => i.Command == "cancel").Enabled);
        Assert.True(idle.ShouldHideOnClose(false));
        Assert.False(idle.ShouldHideOnClose(true));
    }

    [Fact]
    public async Task Palette_executes_modes_actions_and_navigation()
    {
        var d = new Dictation(DictationState.Idle); var t = new Takes(InsertionOutcome.Confirmed);
        var p = new PaletteViewModel(d, t);
        string? nav = null; p.Navigate += a => nav = a;
        var items = p.Search("raw");
        await p.ExecuteAsync(items.First(i => i.Mode is not null));
        Assert.Equal(DictationMode.Raw, d.Selected);
        await p.ExecuteAsync(p.Search("start").First());
        Assert.Equal(1, d.Toggles);
        Assert.Equal("Copied", await p.ExecuteAsync(p.Search("copy").First()));
        await p.ExecuteAsync(p.Search("settings").First());
        Assert.Equal("settings", nav);
    }

    [Fact]
    public async Task Palette_copy_last_without_takes_says_so()
    {
        var p = new PaletteViewModel(new Dictation(DictationState.Idle), new Takes());
        Assert.Equal("No takes yet.", await p.ExecuteAsync(p.Search("copy").First()));
    }
}

public class StateFollowingTests
{
    sealed class Raising : IDictationControl
    {
        public DictationState State { get; set; }
        public event Action? StateChanged;
        public void Raise() => StateChanged?.Invoke();
        public IReadOnlyList<ModeInfo> ListModes() => [];
        public void SelectMode(DictationMode m) { }
        public Task ToggleAsync() => Task.CompletedTask;
        public Task CancelAsync() => Task.CompletedTask;
    }
    sealed class NoTakes : ITakeActions
    {
        public Task<IReadOnlyList<TranscriptSummary>> ListAsync() => Task.FromResult<IReadOnlyList<TranscriptSummary>>([]);
        public Task<string> CopyAsync(Guid id, bool raw) => Task.FromResult("");
        public Task<string> InsertAsync(Guid id, bool raw) => Task.FromResult("");
    }
    sealed class Cfg : ISettingsSource { public DictationSettings Current { get; } = new(); }

    [Fact]
    public void The_hud_follows_state_changes_that_no_button_caused()
    {
        var d = new Raising();
        var vm = new CommandCenterViewModel(d, new NoTakes(), new NullUsageMeter(), new Cfg());
        vm.Attach();
        d.State = DictationState.Listening; d.Raise();
        Assert.True(vm.Hud.IsVisible);
        Assert.Equal("Listening", vm.Hud.Label);
        d.State = DictationState.Idle; d.Raise();
        Assert.False(vm.Hud.IsVisible);
    }
}

public class DiagnosticsAndShortcutTests
{
    sealed class Src(params DiagnosticEvent[] e) : IDiagnosticsSource
    {
        public string Folder => "logs";
        public IReadOnlyList<DiagnosticEvent> Recent(int max) => e;
    }

    [Fact]
    public void Diagnostics_rows_explain_problems_in_plain_language()
    {
        var vm = new DiagnosticsViewModel(new Src(
            new DiagnosticEvent { Kind = DiagnosticKind.InsertionResult, Insertion = InsertionOutcome.Held, Strategy = InsertionStrategy.CopyOnly, Reason = ReasonCode.TargetWindowChanged },
            new DiagnosticEvent { Kind = DiagnosticKind.TranscriptionResult, Provider = ProviderId.None, UsedFallback = true }));
        vm.Refresh();
        Assert.Equal(2, vm.Rows.Count);
        Assert.Single(vm.Problems());
        Assert.Contains("1 need attention", vm.Summary);
        Assert.Contains("offline fallback", vm.Rows[1].Detail);
    }

    [Fact]
    public void An_empty_log_says_so() { var vm = new DiagnosticsViewModel(new Src()); vm.Refresh(); Assert.StartsWith("No diagnostics", vm.Summary); }

    sealed class Ed : ISettingsEditor
    {
        public EditableSettings S = new(new UsageCaps(), RecordingStyle.Hold, ClipboardPolicy.KeepDictatedText, false, true, true);
        public EditableSettings Load() => S; public void Save(EditableSettings s) => S = s;
    }

    [Fact]
    public void An_unusable_shortcut_is_refused_and_a_good_one_saves_and_raises_saved()
    {
        var ed = new Ed(); int saved = 0;
        var vm = new SettingsViewModel(ed, k => k is "F9" or "Pause");
        vm.Saved += () => saved++;
        vm.Load();
        vm.Shortcut = "Ctrl+Z";
        Assert.False(vm.Save());
        Assert.Equal(0, saved);
        vm.Shortcut = "Pause";
        Assert.True(vm.Save());
        Assert.Equal("Pause", ed.S.Shortcut);
        Assert.Equal(1, saved);
    }
}

public class RecoveryAttemptTests
{
    sealed class Src : IRecoveryTransactions
    {
        public string? Copied;
        public IReadOnlyList<InsertionTransaction> Recent(int c) =>
        [
            new(Guid.NewGuid(), new TargetInfo(), "kept text", InsertionStrategy.CopyOnly, InsertionOutcome.Held, ReasonCode.TargetWindowChanged, "kept text"),
            new(Guid.NewGuid(), new TargetInfo(), "fine", InsertionStrategy.UiaValue, InsertionOutcome.Confirmed, ReasonCode.None, "fine"),
        ];
        public Task<string> CopyTextAsync(string t) { Copied = t; return Task.FromResult("Copied"); }
    }
    sealed class NoTakes : ITakeActions
    {
        public Task<IReadOnlyList<TranscriptSummary>> ListAsync() => Task.FromResult<IReadOnlyList<TranscriptSummary>>([]);
        public Task<string> CopyAsync(Guid id, bool raw) => Task.FromResult("");
        public Task<string> InsertAsync(Guid id, bool raw) => Task.FromResult("");
    }

    [Fact]
    public async Task Held_attempts_are_listed_and_their_text_can_be_copied_without_keys()
    {
        var src = new Src(); var vm = new RecoveryViewModel(new NoTakes(), src);
        await vm.RefreshAsync();
        var a = Assert.Single(vm.Attempts);
        Assert.Equal(InsertionOutcome.Held, a.Outcome);
        Assert.Contains("1 attempt", vm.Message);
        await vm.CopyAttemptAsync(0);
        Assert.Equal("kept text", src.Copied);
    }
}
