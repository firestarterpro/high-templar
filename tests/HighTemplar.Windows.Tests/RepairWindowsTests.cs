using HighTemplar.Application;
using HighTemplar.Engine;
using HighTemplar.Persistence;
using HighTemplar.ViewModels;
using HighTemplar.Windows;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HighTemplar.Windows.Tests;

public class ProtectionEvidenceTests
{
    static readonly UiaEvidence Unknown = new(false, false, false, "");
    static readonly UiaEvidence SafeField = new(true, false, true, "Edit");
    static readonly UiaEvidence Password = new(true, true, true, "Edit");

    [Theory]
    [InlineData(TargetClass.BrowserEditable)]
    [InlineData(TargetClass.ElectronEditor)]
    public void A_browser_whose_uia_did_not_answer_is_unverified_not_assumed_safe(TargetClass cls)
    {
        var (prot, unverified) = ControlHeuristics.ResolveProtection(cls, false, true, Unknown, true);
        Assert.False(prot);
        Assert.True(unverified);
    }

    [Fact]
    public void Known_evidence_always_wins_over_the_guess()
    {
        Assert.Equal((false, false), ControlHeuristics.ResolveProtection(TargetClass.BrowserEditable, false, true, SafeField, true));
        Assert.Equal((true, false), ControlHeuristics.ResolveProtection(TargetClass.BrowserEditable, false, true, Password, true));
        Assert.Equal((true, false), ControlHeuristics.ResolveProtection(TargetClass.PlainEditor, true, true, null, true));
    }

    [Fact]
    public void Win32_editors_and_windows_uia_was_never_asked_about_are_not_marked_unverified()
    {
        Assert.Equal((false, false), ControlHeuristics.ResolveProtection(TargetClass.PlainEditor, false, true, Unknown, true));
        Assert.Equal((false, false), ControlHeuristics.ResolveProtection(TargetClass.BrowserEditable, false, true, null, false)); // not in front: asked later, at insertion time
    }

    [Fact]
    public void An_unknown_class_with_no_focused_win32_control_is_unverified()
    {
        Assert.Equal((false, true), ControlHeuristics.ResolveProtection(TargetClass.Unknown, false, false, Unknown, true));
        Assert.Equal((false, true), ControlHeuristics.ResolveProtection(TargetClass.Unknown, false, true, Unknown, true)); // UIA gave no answer for a host whose password boxes Win32 cannot see: fail closed
    }

    [Fact]
    public void An_unverified_destination_is_planned_as_copy_only_and_is_degradable_not_held()
    {
        var t = new TargetInfo { ProcessName = "chrome", Class = TargetClass.BrowserEditable, ProtectionUnverified = true };
        var plan = InsertionPlanner.Plan(t, AppProfiles.Find("chrome"), ClipboardPolicy.KeepDictatedText);
        Assert.Equal(InsertionStrategy.CopyOnly, plan.Strategy);
        Assert.Equal(ReasonCode.TargetProtectionUnverified, plan.Reason);
        Assert.Equal(ReasonCode.TargetProtectionUnverified, TargetEvaluator.Evaluate(t, t));
        Assert.True(TargetEvaluator.IsDegradable(ReasonCode.TargetProtectionUnverified));
    }
}

public class InsertionServiceRepairTests
{
    sealed class Targets(Func<TargetInfo, TargetInfo> observe) : ITargetService
    {
        public Task<TargetInfo> CaptureAsync(CancellationToken ct) => Task.FromResult(new TargetInfo());
        public Task<TargetInfo> ObserveAsync(TargetInfo c, CancellationToken ct) => Task.FromResult(observe(c));
    }

    sealed class SlowInserter : IUiaInserter
    {
        int now, max;
        public int Max => max;
        public UiaInsertOutcome TryInsertIntoEmptyField(string text)
        {
            int n = Interlocked.Increment(ref now);
            int seen; while ((seen = max) < n && Interlocked.CompareExchange(ref max, n, seen) != seen) { }
            Thread.Sleep(80);
            Interlocked.Decrement(ref now);
            return UiaInsertOutcome.Confirmed;
        }
    }

    static readonly AppProfile[] Profiles = [new("fancyapp", TargetClass.PlainEditor, AllowUiaValue: true)];
    static TargetInfo Target() => new() { WindowHandle = 5, ProcessId = 9, ProcessName = "fancyapp", SupportsUiaValue = true, Class = TargetClass.PlainEditor };

    [Fact]
    public async Task Concurrent_insertions_are_serialized_so_clipboard_and_keystrokes_never_interleave()
    {
        var uia = new SlowInserter();
        var svc = new WinInsertionService(new Targets(c => c), new ClipboardAccess(), Profiles, uia, new InsertionSeams { Foreground = () => 5 });
        var requests = Enumerable.Range(0, 4).Select(i => Task.Run(() =>
            svc.InsertAsync(new(Target(), "synthetic " + i, ClipboardPolicy.KeepDictatedText, Guid.NewGuid()), default))).ToArray();
        var results = await Task.WhenAll(requests);
        Assert.All(results, r => Assert.Equal(InsertionOutcome.Confirmed, r.Outcome));
        Assert.Equal(1, uia.Max);
    }

    [Fact]
    public async Task A_field_that_turns_protected_after_the_caller_checked_is_refused_and_the_clipboard_is_left_alone()
    {
        var clipboard = new ClipboardAccess();
        uint before = clipboard.Capture().Sequence;
        var svc = new WinInsertionService(new Targets(c => c with { IsProtectedField = true }), clipboard, Profiles, new SlowInserter());
        var r = await svc.InsertAsync(new(Target(), "synthetic text that must not be copied", ClipboardPolicy.KeepDictatedText, Guid.NewGuid()), default);
        Assert.Equal(InsertionOutcome.Refused, r.Outcome);
        Assert.Equal(ReasonCode.TargetProtectedField, r.Reason);
        Assert.Equal(before, clipboard.Capture().Sequence);
    }
}

public class ProductionCompositionTests
{
    sealed class Plain : IBlobProtector
    {
        public byte[] Protect(byte[] data) => data;
        public byte[] Unprotect(byte[] data) => data;
    }

    sealed class FakeProbe : IUiaProbe, IUiaInserter
    {
        public UiaEvidence ReadFocused() => new(true, false, true, "Edit");
        public UiaInsertOutcome TryInsertIntoEmptyField(string text) => UiaInsertOutcome.NotApplicable;
    }

    [Fact]
    public async Task The_whole_app_container_resolves_every_service_the_composition_root_asks_for_and_the_surface_can_be_built_from_it()
    {
        var root = Path.Combine(Path.GetTempPath(), "ht-prod-" + Guid.NewGuid().ToString("N"));
        try
        {
            // The same registration order and helpers as App.OnLaunched (AddHighTemplarShell is shared with the real app).
            var services = new ServiceCollection();
            services.AddHighTemplarPersistence(root, new Plain());
            services.AddHighTemplarApplication(Path.Combine(root, "Offline"));
            services.AddHighTemplarWindows(new FakeProbe());
            services.AddHighTemplarShell(k => KeyNames.TryParse(k, out _));
            using var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

            foreach (var t in new[]
            {
                typeof(PrototypeStateMigrator), typeof(ProtectedSettingsStore), typeof(ProtectedTranscriptStore), typeof(CommandCenterViewModel),
                typeof(PaletteViewModel), typeof(SettingsViewModel), typeof(DiagnosticsViewModel), typeof(RecoveryViewModel), typeof(TrayViewModel),
                typeof(ISettingsSource), typeof(IDictationControl), typeof(DictationService), typeof(RecentTranscripts), typeof(ITranscriptStore),
                typeof(IUsageMeter), typeof(IInsertionService), typeof(ITargetService), typeof(IClock), typeof(ITransformProvider),
                typeof(TranscriptUseCases), typeof(IInsertionTransactionLog), typeof(IRecoveryTransactions), typeof(IAudioSource)
            })
                Assert.NotNull(sp.GetRequiredService(t));

            // What the pipeline gets from the container: the clipboard reader that clipboard modes need was missing in production.
            Assert.IsType<ClipboardTextReader>(sp.GetRequiredService<IClipboardReader>());
            Assert.IsType<WinInsertionService>(sp.GetRequiredService<IInsertionService>());
            Assert.Same(sp.GetRequiredService<IUsageMeter>(), sp.GetRequiredService<UsageMeter>()); // one meter, the persisted one

            // StartSurface()'s construction, with no-op UI callbacks.
            var host = new SurfaceHostAdapter(sp.GetRequiredService<DictationService>(), sp.GetRequiredService<RecentTranscripts>(), sp.GetRequiredService<ITranscriptStore>(),
                sp.GetRequiredService<IUsageMeter>(), sp.GetRequiredService<ISettingsSource>(), sp.GetRequiredService<IInsertionService>(),
                sp.GetRequiredService<ITargetService>(), sp.GetRequiredService<IClock>(), _ => { }, () => { }, sp.GetRequiredService<TranscriptUseCases>());
            var ep = new SurfaceEndpoint(host, new TransformChunkEditor(sp.GetRequiredService<ITransformProvider>(), sp.GetRequiredService<IClock>()));
            var hello = await ep.HandleAsync(new(1, "req", "h", "hello", false, new System.Text.Json.Nodes.JsonObject { ["contract"] = new System.Text.Json.Nodes.JsonObject { ["major"] = 1 } }), default);
            Assert.True(hello.Body!["ok"]!.GetValue<bool>());
            var intents = hello.Body["intents"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
            Assert.Contains("transcript.select", intents);
            Assert.Contains("transcript.transform", intents);
            Assert.DoesNotContain("record.hold.start", intents);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
