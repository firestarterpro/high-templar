using System.Reflection;
using HighTemplar.Application;
using HighTemplar.Engine;
using HighTemplar.Persistence;
using HighTemplar.ViewModels;
using HighTemplar.Windows;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HighTemplar.Windows.Tests;

public class Pass2AppHoldToTalkTests
{
    sealed class Hold(params Result<Guid>[] startResults) : IHoldDictation
    {
        readonly Queue<Result<Guid>> results = new(startResults);
        public readonly List<string> Calls = [];
        public Task HoldStartAsync() => TryHoldStartAsync();
        public Task<Result<Guid>> TryHoldStartAsync()
        {
            lock (Calls) Calls.Add("start");
            var r = results.Count > 0 ? results.Dequeue() : Result<Guid>.Success(Guid.NewGuid());
            return Task.FromResult(r);
        }
        public Task HoldStopAsync() { lock (Calls) Calls.Add("stop"); return Task.CompletedTask; }
        public int Count(string call) { lock (Calls) return Calls.Count(c => c == call); }
    }

    static async Task WaitFor(Func<bool> condition)
    {
        for (int i = 0; i < 400 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    [Fact]
    public async Task A_refused_start_is_reported_with_its_reason_and_a_later_press_can_start_again()
    {
        volatile_down = false;
        var hold = new Hold(Result<Guid>.Fail(ReasonCode.AudioDeviceUnavailable, "No input device."));
        var failures = new List<ReasonCode>();
        using var c = new HoldToTalkController(new HoldKeyWatcher(0x78, vk => vk == 0x78 && volatile_down, TimeSpan.FromMilliseconds(5)), hold, () => true);
        c.StartFailed += r => { lock (failures) failures.Add(r); };
        c.Start();
        await Task.Delay(20);
        volatile_down = true; await WaitFor(() => hold.Count("start") == 1);
        volatile_down = false; await Task.Delay(40); await c.Idle();
        Assert.Equal([ReasonCode.AudioDeviceUnavailable], failures);
        Assert.Equal(0, hold.Count("stop")); // nothing was started, so nothing is stopped

        volatile_down = true; await WaitFor(() => hold.Count("start") == 2); // the refused start did not leave the controller stuck
        volatile_down = false; await WaitFor(() => hold.Count("stop") == 1);
        Assert.Single(failures);
    }

    [Fact]
    public async Task An_already_running_session_is_a_normal_re_press_and_is_not_reported()
    {
        volatile_down = false;
        var hold = new Hold(Result<Guid>.Fail(ReasonCode.AlreadyRunning, "running"));
        var failures = new List<ReasonCode>();
        using var c = new HoldToTalkController(new HoldKeyWatcher(0x78, vk => vk == 0x78 && volatile_down, TimeSpan.FromMilliseconds(5)), hold, () => true);
        c.StartFailed += failures.Add;
        c.Start();
        await Task.Delay(20);
        volatile_down = true; await WaitFor(() => hold.Count("start") == 1);
        volatile_down = false; await Task.Delay(40); await c.Idle();
        Assert.Empty(failures);
        Assert.Equal(0, hold.Count("stop"));
    }

    [Fact]
    public async Task Disposing_the_controller_while_the_key_is_held_stops_the_session_once()
    {
        volatile_down = false;
        var hold = new Hold();
        var c = new HoldToTalkController(new HoldKeyWatcher(0x78, vk => vk == 0x78 && volatile_down, TimeSpan.FromMilliseconds(5)), hold, () => true);
        c.Start();
        await Task.Delay(20);
        volatile_down = true; await WaitFor(() => hold.Count("start") == 1);
        c.Dispose();                // what BindHold does on a settings save, or Quit
        c.Dispose();                // idempotent
        await c.Idle();
        Assert.Equal(1, hold.Count("stop"));
        volatile_down = false; await Task.Delay(40); await c.Idle();
        Assert.Equal(1, hold.Count("stop")); // the key release after dispose does not stop a second time
        Assert.Equal(1, hold.Count("start"));
    }

    [Fact]
    public async Task Disposing_an_idle_controller_stops_nothing()
    {
        volatile_down = false;
        var hold = new Hold();
        var c = new HoldToTalkController(new HoldKeyWatcher(0x78, vk => vk == 0x78 && volatile_down, TimeSpan.FromMilliseconds(5)), hold, () => true);
        c.Start(); c.Dispose();
        await c.Idle();
        Assert.Empty(hold.Calls);
    }

    static volatile bool volatile_down;
}

public class Pass2AppProductionCompositionTests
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

    static T? FieldOfType<T>(object owner) where T : class =>
        owner.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(f => typeof(T).IsAssignableFrom(f.FieldType)).Select(f => f.GetValue(owner)).OfType<T>().FirstOrDefault();

    [Fact]
    public void Every_optional_service_the_pipeline_and_coordinator_accept_is_actually_supplied_in_the_real_app_container()
    {
        var root = Path.Combine(Path.GetTempPath(), "ht-pass2app-" + Guid.NewGuid().ToString("N"));
        try
        {
            var services = new ServiceCollection();
            services.AddHighTemplarPersistence(root, new Plain());
            services.AddHighTemplarApplication(Path.Combine(root, "Offline"));
            services.AddHighTemplarWindows(new FakeProbe());
            services.AddHighTemplarShell(k => KeyNames.TryParse(k, out _));
            using var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

            var pipeline = sp.GetRequiredService<ModePipeline>();
            var coordinator = sp.GetRequiredService<DictationCoordinator>();
            Assert.IsType<ClipboardTextReader>(FieldOfType<IClipboardReader>(pipeline));
            Assert.Same(sp.GetRequiredService<PreferenceBook>(), FieldOfType<PreferenceBook>(pipeline));
            Assert.NotNull(FieldOfType<IOfflineTranscriber>(coordinator));
            Assert.Same(sp.GetRequiredService<IInsertionTransactionLog>(), coordinator.TransactionLog);
            Assert.IsType<ProtectedGlossaryStore>(sp.GetRequiredService<IGlossarySource>());
            Assert.Same(sp.GetRequiredService<IUsageMeter>(), FieldOfType<IUsageMeter>(coordinator));
            // The recovery screen reads the same log the coordinator writes.
            Assert.NotNull(sp.GetRequiredService<RecoveryViewModel>());
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void A_seeded_app_mode_preference_changes_the_mode_the_real_container_resolves()
    {
        var root = Path.Combine(Path.GetTempPath(), "ht-pass2app-" + Guid.NewGuid().ToString("N"));
        try
        {
            var services = new ServiceCollection();
            services.AddHighTemplarPersistence(root, new Plain());
            services.AddHighTemplarApplication(Path.Combine(root, "Offline"));
            services.AddHighTemplarWindows(new FakeProbe());
            using var sp = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
            sp.GetRequiredService<ProtectedSettingsStore>().Update(p => p with
            {
                Preferences = [new(Guid.NewGuid(), PreferenceKind.AppMode, "", "Coding", "notepad", 1, true)]
            });
            var mode = sp.GetRequiredService<IModeResolver>().Resolve("hello there", "notepad", new DictationSettings { Mode = DictationMode.Clean, AutoMode = true });
            Assert.Equal(ModeCatalog.Canonical(DictationMode.Coding), mode);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
