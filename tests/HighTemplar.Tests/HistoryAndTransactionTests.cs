using HighTemplar.Engine;
using HighTemplar.Persistence;

namespace HighTemplar.Tests;

public class HistoryStoreTests
{
    static async Task Fill(ProtectedTranscriptStore s, FakeClock clock, int n, double ageDays)
    {
        for (int i = 0; i < n; i++)
        {
            var id = Guid.NewGuid();
            await s.SaveAsync(new Transcript { Id = id, TakeId = id, Captured = clock.UtcNow.AddDays(-ageDays + i * 0.01), RawText = $"take {i}" }, default);
        }
    }

    [Fact]
    public async Task Retention_count_keeps_that_many_old_takes_and_audio_is_never_retained()
    {
        using var dir = new TempDir();
        var clock = new FakeClock();
        var store = new ProtectedTranscriptStore(new ProtectedFile(dir.File("t.dat"), new XorProtector()), clock) { RetentionCount = 5 };
        ITranscriptHistoryStore history = store;
        await Fill(store, clock, 8, 10);
        Assert.Equal(5, await store.CountAsync(default));
        Assert.Equal(5, history.RetentionCount);
        Assert.False(history.RetainAudio);
    }

    [Fact]
    public async Task Retention_count_never_drops_below_the_three_recent_takes()
    {
        using var dir = new TempDir();
        var clock = new FakeClock();
        var store = new ProtectedTranscriptStore(new ProtectedFile(dir.File("t.dat"), new XorProtector()), clock) { RetentionCount = 0 };
        await Fill(store, clock, 6, 10);
        Assert.Equal(3, await store.CountAsync(default));
    }

    [Fact]
    public async Task Clear_empties_the_history_and_survives_a_reload()
    {
        using var dir = new TempDir();
        var clock = new FakeClock();
        var store = new ProtectedTranscriptStore(new ProtectedFile(dir.File("t.dat"), new XorProtector()), clock);
        await Fill(store, clock, 2, 0);
        await store.ClearAsync(default);
        Assert.Equal(0, await store.CountAsync(default));
        var again = new ProtectedTranscriptStore(new ProtectedFile(dir.File("t.dat"), new XorProtector()), clock);
        Assert.Empty(await again.RecentAsync(3, default));
    }
}

public class InsertionTransactionTests
{
    [Fact]
    public void Log_is_newest_first_bounded_and_finds_the_latest_needing_recovery()
    {
        var log = new InsertionTransactionLog(2);
        InsertionTransaction T(string text, InsertionOutcome o) => new(Guid.NewGuid(), new TargetInfo(), text, InsertionStrategy.ClipboardPaste, o, ReasonCode.None, text);
        log.Add(T("a", InsertionOutcome.Failed)); log.Add(T("b", InsertionOutcome.Confirmed)); log.Add(T("c", InsertionOutcome.Confirmed));
        Assert.Equal(["c", "b"], log.Recent(5).Select(t => t.IntendedText));
        Assert.Null(log.LatestNeedingRecovery());   // the failed one fell off the end
        log.Add(T("d", InsertionOutcome.Unconfirmed));
        Assert.Equal("d", log.LatestNeedingRecovery()!.RecoveryText);
    }

    [Fact]
    public async Task A_confirmed_insertion_is_logged_without_needing_recovery()
    {
        var rig = new Rig(Rig.OneUtterance());
        var done = new TaskCompletionSource<SessionResult>();
        rig.Coordinator.SessionEnded += r => done.TrySetResult(r);
        await rig.Coordinator.StartAsync(RecordingStyle.Tap);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var t = Assert.Single(rig.TransactionLog.Recent(5));
        Assert.Equal(InsertionOutcome.Confirmed, t.Outcome);
        Assert.Equal("Hello world.", t.IntendedText);
        Assert.False(t.NeedsRecovery);
        Assert.Null(t.PreviousClipboardText);
    }

    [Fact]
    public async Task A_failed_insertion_keeps_the_text_for_recovery()
    {
        var rig = new Rig(Rig.OneUtterance());
        rig.Insertion.Result = new InsertionResult(InsertionOutcome.Failed, ReasonCode.InsertionFailed, InsertionStrategy.ClipboardPaste);
        var done = new TaskCompletionSource<SessionResult>();
        rig.Coordinator.SessionEnded += r => done.TrySetResult(r);
        await rig.Coordinator.StartAsync(RecordingStyle.Tap);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var t = rig.TransactionLog.LatestNeedingRecovery()!;
        Assert.Equal("Hello world.", t.RecoveryText);
        Assert.Equal(ReasonCode.InsertionFailed, t.Reason);
    }

    [Fact]
    public async Task A_protected_field_hold_is_logged_as_refused_without_the_text()
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Targets.Observe = c => c with { IsProtectedField = true }));
        var done = new TaskCompletionSource<SessionResult>();
        rig.Coordinator.SessionEnded += r => done.TrySetResult(r);
        await rig.Coordinator.StartAsync(RecordingStyle.Tap);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var t = Assert.Single(rig.TransactionLog.Recent(5));
        Assert.True(t.NeedsRecovery);
        Assert.Equal(InsertionOutcome.Refused, t.Outcome);
        // The words stay in the (masked) transcript store; the recovery log never carries text dictated into a protected field.
        Assert.Equal("", t.RecoveryText);
        Assert.Equal("", t.IntendedText);
    }
}

public class RecoveryListTests
{
    [Fact]
    public async Task Recovery_uses_the_retention_count_while_the_control_window_stays_at_three()
    {
        using var dir = new TempDir();
        var clock = new FakeClock();
        var store = new ProtectedTranscriptStore(new ProtectedFile(dir.File("t.dat"), new XorProtector()), clock) { RetentionCount = 8 };
        for (int i = 0; i < 10; i++)
        {
            var id = Guid.NewGuid();
            await store.SaveAsync(new Transcript { Id = id, TakeId = id, Captured = clock.UtcNow.AddMinutes(i), RawText = $"t{i}" }, default);
        }
        var recent = new RecentTranscripts(store);
        Assert.Equal(3, (await recent.ListAsync()).Count);
        Assert.Equal(8, (await recent.RecoveryListAsync()).Count);
        Assert.Equal("t9", (await recent.RecoveryListAsync())[0].RawText);
    }
}
