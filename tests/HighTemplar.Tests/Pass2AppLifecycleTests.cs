using HighTemplar.Application;
using HighTemplar.Persistence;
using Xunit;

namespace HighTemplar.Tests;

public class Pass2AppShutdownTests
{
    static readonly ShutdownBudget Tiny = new(TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(80));

    sealed class Session(List<string> log, bool active = true) : IShutdownSession
    {
        public bool IsActive { get; set; } = active;
        public Func<Task> OnStop { get; set; } = () => Task.CompletedTask;
        public Func<Task> OnCancel { get; set; } = () => Task.CompletedTask;
        public Task StopAsync() { log.Add("stop"); return OnStop(); }
        public Task CancelAsync() { log.Add("cancel"); return OnCancel(); }
    }

    sealed class Owned(List<string> log, string name, Exception? throws = null) : IDisposable
    {
        public int Disposed;
        public void Dispose() { Disposed++; log.Add("dispose " + name); if (throws is not null) throw throws; }
    }

    sealed class OwnedAsync(List<string> log, string name, Func<Task>? body = null) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() { log.Add("dispose " + name); if (body is not null) await body(); }
    }

    [Fact]
    public async Task An_active_session_is_stopped_before_anything_is_disposed()
    {
        var log = new List<string>();
        await AppShutdown.RunAsync(new Session(log), Tiny, [new Owned(log, "probe"), new OwnedAsync(log, "surface")]);
        Assert.Equal(["stop", "dispose probe", "dispose surface"], log);
    }

    [Fact]
    public async Task An_idle_session_is_left_alone()
    {
        var log = new List<string>();
        await AppShutdown.RunAsync(new Session(log, active: false), Tiny, [new Owned(log, "probe")]);
        Assert.Equal(["dispose probe"], log);
    }

    [Fact]
    public async Task A_stop_that_never_finishes_is_bounded_by_its_budget_then_cancelled()
    {
        var log = new List<string>(); var problems = new List<string>();
        var never = new TaskCompletionSource();
        var session = new Session(log) { OnStop = () => never.Task };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await AppShutdown.RunAsync(session, Tiny, [new Owned(log, "probe")], problems.Add);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Equal(["stop", "cancel", "dispose probe"], log);
        Assert.Contains(problems, p => p.Contains("timed out"));
    }

    [Fact]
    public async Task A_stop_that_throws_falls_back_to_cancel_and_still_disposes()
    {
        var log = new List<string>();
        var session = new Session(log) { OnStop = () => Task.FromException(new InvalidOperationException("boom")) };
        var probe = new Owned(log, "probe");
        await AppShutdown.RunAsync(session, Tiny, [probe]);
        Assert.Equal(["stop", "cancel", "dispose probe"], log);
        Assert.Equal(1, probe.Disposed);
    }

    [Fact]
    public async Task A_throwing_or_hanging_disposable_does_not_stop_the_later_ones_and_each_runs_once()
    {
        var log = new List<string>(); var problems = new List<string>();
        var bad = new Owned(log, "bad", new InvalidOperationException("boom"));
        var hang = new OwnedAsync(log, "hang", () => new TaskCompletionSource().Task);
        var probe = new Owned(log, "probe");
        var provider = new OwnedAsync(log, "provider");
        await AppShutdown.RunAsync(null, Tiny, [bad, null, hang, probe, provider], problems.Add);
        Assert.Equal(["dispose bad", "dispose hang", "dispose probe", "dispose provider"], log);
        Assert.Equal(1, probe.Disposed);
        Assert.Contains(problems, p => p.StartsWith("Owned"));
        Assert.Contains(problems, p => p.Contains("timed out"));
    }
}

public class Pass2AppTraceLogTests
{
    [Fact]
    public void Eight_threads_writing_at_once_lose_no_lines_and_the_folder_is_created()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "logs", "surface-trace.log"); // the logs folder does not exist yet
        var log = new RollingTraceLog(path);
        Parallel.For(0, 8, new ParallelOptions { MaxDegreeOfParallelism = 8 }, t => { for (int i = 0; i < 500; i++) log.Write($"t{t} line {i}"); });
        int lines = File.ReadAllLines(path).Length + (File.Exists(log.BackupPath) ? File.ReadAllLines(log.BackupPath).Length : 0);
        Assert.Equal(4000, lines);
        Assert.Equal(0, log.WriteFailures);
    }

    [Fact]
    public void The_file_stays_under_its_cap_and_the_previous_content_becomes_the_single_backup()
    {
        using var dir = new TempDir();
        var path = Path.Combine(dir.Path, "trace.log");
        var log = new RollingTraceLog(path, maxBytes: 2000);
        for (int i = 0; i < 400; i++) log.Write($"line {i:D4} 0123456789012345678901234567890");
        Assert.True(new FileInfo(path).Length <= 2000);
        Assert.True(File.Exists(log.BackupPath));
        Assert.EndsWith("trace.1.log", log.BackupPath);
        Assert.True(new FileInfo(log.BackupPath).Length <= 2000);
        Assert.Contains("line 0399", File.ReadAllText(path)); // the newest line is in the live file
        Assert.Equal(2, Directory.GetFiles(dir.Path).Length);
    }

    [Fact]
    public void The_default_cap_is_one_megabyte()
    {
        Assert.Equal(1024 * 1024, RollingTraceLog.DefaultMaxBytes);
    }

    [Fact]
    public void A_path_that_cannot_be_written_never_throws()
    {
        using var dir = new TempDir();
        var blocker = Path.Combine(dir.Path, "blocker");
        File.WriteAllText(blocker, "a file, not a folder");
        var log = new RollingTraceLog(Path.Combine(blocker, "sub", "trace.log"));
        log.Write("x");
        Assert.Equal(1, log.WriteFailures);
    }

    [Fact]
    public void The_start_error_file_is_written_even_when_the_logs_folder_does_not_exist_yet()
    {
        using var dir = new TempDir();
        var logs = new HighTemplarPaths(dir.Path).Logs;
        Assert.False(Directory.Exists(logs));
        Assert.True(StartupErrorLog.TryWrite(logs, "surface-start-error.txt", "IOException: example"));
        Assert.Equal("IOException: example", File.ReadAllText(Path.Combine(logs, "surface-start-error.txt")));
    }

    [Fact]
    public void An_unwritable_start_error_location_reports_false_instead_of_throwing()
    {
        using var dir = new TempDir();
        var blocker = Path.Combine(dir.Path, "blocker");
        File.WriteAllText(blocker, "x");
        Assert.False(StartupErrorLog.TryWrite(Path.Combine(blocker, "logs"), "e.txt", "x"));
    }
}
