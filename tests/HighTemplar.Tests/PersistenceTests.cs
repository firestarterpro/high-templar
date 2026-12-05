using System.Text;
using System.Text.Json;
using HighTemplar.Engine;
using HighTemplar.Persistence;
using Xunit;

namespace HighTemplar.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ht2-test-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
}

public class ProtectedStateTests
{
    [Fact]
    public void Settings_round_trip_and_default_when_absent_and_the_file_is_not_plaintext()
    {
        using var dir = new TempDir();
        var file = new ProtectedFile(dir.File("settings.dat"), new XorProtector());
        var store = new ProtectedSettingsStore(file);
        Assert.False(store.Exists);
        Assert.Equal(DictationMode.Clean, store.Persisted.Mode);

        store.Update(p => p with { Mode = DictationMode.Coding, GroqApiKey = "gsk_supersecret", ClipboardPolicy = ClipboardPolicy.PreservePreviousText });
        string bytes = Encoding.UTF8.GetString(File.ReadAllBytes(file.Path));
        Assert.DoesNotContain("gsk_supersecret", bytes);
        Assert.False(File.Exists(file.Path + ".tmp"));

        var reloaded = new ProtectedSettingsStore(new ProtectedFile(file.Path, new XorProtector()));
        Assert.Equal(DictationMode.Coding, reloaded.Persisted.Mode);
        Assert.Equal("gsk_supersecret", ((IProviderSettings)reloaded).GroqApiKey);
        Assert.Equal(ClipboardPolicy.PreservePreviousText, ((ISettingsSource)reloaded).Current.ClipboardPolicy);
    }

    [Fact]
    public void Another_user_or_key_cannot_read_the_state()
    {
        using var dir = new TempDir();
        var file = new ProtectedFile(dir.File("s.dat"), new XorProtector(0x11));
        file.Write(new PersistedSettings());
        var wrong = new ProtectedFile(file.Path, new XorProtector(0x22));
        Assert.Throws<StateAccessException>(() => wrong.Read<PersistedSettings>());
    }

    [Fact]
    public async Task Transcripts_keep_raw_and_transformed_separately_across_reloads()
    {
        using var dir = new TempDir();
        var clock = new FakeClock();
        var store = new ProtectedTranscriptStore(new ProtectedFile(dir.File("t.dat"), new XorProtector()), clock);
        var id = Guid.NewGuid();
        var t = new Transcript { Id = id, TakeId = id, Captured = clock.UtcNow, RawText = "um hello", TransformedText = "Hello.", Transform = TransformOutcome.Succeeded };
        await store.SaveAsync(t, default);
        await store.SaveAsync(t with { LastInsertion = new(InsertionOutcome.Confirmed, ReasonCode.None, InsertionStrategy.ClipboardPaste, clock.UtcNow) }, default);

        var again = new ProtectedTranscriptStore(new ProtectedFile(dir.File("t.dat"), new XorProtector()), clock);
        var loaded = (await again.GetAsync(id, default))!;
        Assert.Equal("um hello", loaded.RawText);
        Assert.Equal("Hello.", loaded.TransformedText);
        Assert.Equal(InsertionOutcome.Confirmed, loaded.LastInsertion!.Outcome);
        Assert.Equal(1, await again.CountAsync(default));
        Assert.DoesNotContain("um hello", Encoding.UTF8.GetString(File.ReadAllBytes(dir.File("t.dat"))));
    }

    [Fact]
    public async Task Retention_drops_old_history_but_always_keeps_the_newest_three()
    {
        using var dir = new TempDir();
        var clock = new FakeClock();
        var store = new ProtectedTranscriptStore(new ProtectedFile(dir.File("t.dat"), new XorProtector()), clock);
        for (int i = 0; i < 6; i++)
        {
            var id = Guid.NewGuid();
            await store.SaveAsync(new Transcript { Id = id, TakeId = id, Captured = clock.UtcNow.AddDays(-10 + i * 0.01), RawText = $"old {i}" }, default);
        }
        Assert.Equal(3, await store.CountAsync(default));
        Assert.Equal(["old 5", "old 4", "old 3"], (await store.RecentAsync(3, default)).Select(t => t.RawText));
    }
}

public class DiagnosticsWriterTests
{
    [Fact]
    public void Writes_one_typed_json_line_per_event_with_no_user_content()
    {
        using var dir = new TempDir();
        var clock = new FakeClock();
        var log = new JsonLinesDiagnostics(dir.File("logs"), clock);
        log.Record(new DiagnosticEvent { Timestamp = clock.UtcNow, Kind = DiagnosticKind.InsertionResult, Insertion = InsertionOutcome.Unconfirmed, Strategy = InsertionStrategy.ClipboardPaste, TakeId = Guid.NewGuid() });
        log.Record(new DiagnosticEvent { Timestamp = clock.UtcNow, Kind = DiagnosticKind.TakeCompleted, Outcome = TakeOutcome.Held, Reason = ReasonCode.TargetProtectedField });
        var lines = File.ReadAllLines(Directory.GetFiles(dir.File("logs")).Single());
        Assert.Equal(2, lines.Length);
        using var doc = JsonDocument.Parse(lines[0]);
        Assert.Equal("InsertionResult", doc.RootElement.GetProperty("Kind").GetString());
        Assert.Equal("Unconfirmed", doc.RootElement.GetProperty("Insertion").GetString());
        Assert.Contains("TargetProtectedField", lines[1]);
    }

    [Fact]
    public void Rotates_by_size_and_never_deletes_old_logs()
    {
        using var dir = new TempDir();
        var log = new JsonLinesDiagnostics(dir.File("logs"), new FakeClock(), maxFileBytes: 200);
        for (int i = 0; i < 20; i++) log.Record(new DiagnosticEvent { Kind = DiagnosticKind.StateChanged });
        var files = Directory.GetFiles(dir.File("logs"));
        Assert.True(files.Length > 1);
        Assert.Equal(20, files.Sum(f => File.ReadAllLines(f).Length));
    }

    [Fact]
    public void A_broken_log_location_never_throws_into_dictation()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("blocker"), "x");
        var log = new JsonLinesDiagnostics(dir.File("blocker"), new FakeClock()); // a file where the directory should be
        log.Record(new DiagnosticEvent());
        Assert.Equal(1, log.WriteFailures);
    }
}

public class MigrationTests
{
    const string Prototype = """
    {"SilenceStop":false,"PauseMs":1800,"HardEndMs":40000,"IdleStopMs":90000,"Continuous":true,"GuardMs":500,"Sounds":false,
     "Sensitivity":70,"InputDevice":"USB Mic","Last":5,"Auto":false,"Learning":2,"Shortcut":121,"UseOffline":true,
     "UseOpenAI":true,"OpenAIKey":"sk-openai-DO-NOT-CARRY","Key":"gsk_groq_CARRY",
     "History":[
       {"Id":"11111111-1111-1111-1111-111111111111","Captured":"2026-12-04T10:00:00+00:00","App":"Notepad","Raw":"um fix the bug","Versions":[{"Mode":5,"Text":"Fix the bug."}]},
       {"Id":"22222222-2222-2222-2222-222222222222","Captured":"2026-12-04T11:00:00+00:00","App":"Word","Raw":"plain take","Versions":[{"Mode":0,"Text":"plain take"}]},
       {"Id":"33333333-3333-3333-3333-333333333333","Captured":"2026-12-04T12:00:00+00:00","App":"x","Raw":"...","Versions":[]}
     ],
     "Preferences":[{"Id":"44444444-4444-4444-4444-444444444444","Kind":1,"Input":"jon","Value":"John","Scope":"","Count":3,"Pinned":false}]}
    """;

    sealed record Env(TempDir Dir, HighTemplarPaths Paths, string Source, ProtectedSettingsStore Settings, ProtectedTranscriptStore Transcripts, PrototypeStateMigrator Migrator) : IDisposable
    {
        public void Dispose() => Dir.Dispose();
    }

    static Env Make(string? json = Prototype, byte[]? raw = null)
    {
        var dir = new TempDir();
        var paths = new HighTemplarPaths(dir.File("HighTemplar2"));
        string source = dir.File("prototype-state.dat");
        var p = new XorProtector();
        if (raw is not null) File.WriteAllBytes(source, raw);
        else if (json is not null) File.WriteAllBytes(source, p.Protect(Encoding.UTF8.GetBytes(json)));
        var clock = new FakeClock();
        return new(dir, paths, source, new ProtectedSettingsStore(new ProtectedFile(paths.Settings, p)),
            new ProtectedTranscriptStore(new ProtectedFile(paths.Transcripts, p), clock), new PrototypeStateMigrator(p, paths, source, clock));
    }

    [Fact]
    public async Task Preview_reads_the_prototype_and_writes_nothing()
    {
        using var env = Make();
        var report = await env.Migrator.PreviewAsync();
        Assert.Equal(MigrationStatus.DryRun, report.Status);
        Assert.Equal((2, 1), (report.Transcripts, report.Preferences));
        Assert.False(Directory.Exists(env.Paths.Root));
    }

    [Fact]
    public async Task Migration_maps_state_and_never_modifies_the_prototype_file()
    {
        using var env0 = Make();
        var before = File.ReadAllBytes(env0.Source);
        var mtime = File.GetLastWriteTimeUtc(env0.Source);
        var report = await env0.Migrator.MigrateAsync(env0.Settings, env0.Transcripts);

        Assert.Equal(MigrationStatus.Migrated, report.Status);
        Assert.True(report.GroqKeyCarried);
        Assert.True(report.OpenAiKeySkipped);
        Assert.Equal(before, File.ReadAllBytes(env0.Source));
        Assert.Equal(mtime, File.GetLastWriteTimeUtc(env0.Source));

        var s = env0.Settings.Persisted;
        Assert.Equal(DictationMode.CodexAgent, s.Mode); // prototype Coding maps forward
        Assert.Equal(RecordingStyle.HandsFree, s.Style);
        Assert.False(s.SilenceStop);
        Assert.Equal((1800, 40000, 90000, 500, 70), (s.PauseMs, s.HardEndMs, s.IdleStopMs, s.GuardMs, s.Sensitivity));
        Assert.Equal("F10", s.Shortcut);
        Assert.Equal(LearningLevel.Medium, s.Learning);
        Assert.True(s.UseOffline);
        Assert.Equal("gsk_groq_CARRY", s.GroqApiKey);
        Assert.Single(s.Preferences);

        var recent = await env0.Transcripts.RecentAsync(5, default);
        Assert.Equal(2, recent.Count); // punctuation-only entry skipped
        var coding = recent.Single(t => t.RawText == "um fix the bug");
        Assert.Equal("Fix the bug.", coding.TransformedText);
        Assert.Equal(TransformOutcome.Succeeded, coding.Transform);
        var raw = recent.Single(t => t.RawText == "plain take");
        Assert.Null(raw.TransformedText);
        Assert.Equal(TransformOutcome.Skipped, raw.Transform);

        // The OpenAI key (a paid service) is never copied into 2.0 state, nor the marker.
        string all = Encoding.UTF8.GetString(new XorProtector().Unprotect(File.ReadAllBytes(env0.Paths.Settings))) + File.ReadAllText(env0.Paths.MigrationMarker);
        Assert.DoesNotContain("sk-openai", all);
        Assert.DoesNotContain("fix the bug", File.ReadAllText(env0.Paths.MigrationMarker));
    }

    [Fact]
    public async Task Second_run_is_a_noop_and_existing_2_0_state_is_never_overwritten()
    {
        using var env = Make();
        await env.Migrator.MigrateAsync(env.Settings, env.Transcripts);
        env.Settings.Update(p => p with { Mode = DictationMode.Formal });
        var again = await env.Migrator.MigrateAsync(env.Settings, env.Transcripts);
        Assert.Equal(MigrationStatus.AlreadyMigrated, again.Status);
        Assert.Equal(DictationMode.Formal, env.Settings.Persisted.Mode);

        using var other = Make();
        other.Settings.Update(p => p with { Mode = DictationMode.Shorthand, GroqApiKey = "gsk_existing" });
        var blocked = await other.Migrator.MigrateAsync(other.Settings, other.Transcripts);
        Assert.Equal(MigrationStatus.DestinationNotEmpty, blocked.Status);
        Assert.Equal(DictationMode.Shorthand, other.Settings.Persisted.Mode);
        Assert.False(File.Exists(other.Paths.MigrationMarker));
    }

    [Fact]
    public async Task Keyless_defaults_written_by_an_earlier_launch_do_not_block_carrying_the_key_over()
    {
        using var env = Make();
        env.Settings.Update(p => p with { Mode = DictationMode.Shorthand }); // an earlier 2.0 launch wrote defaults with no key
        var report = await env.Migrator.MigrateAsync(env.Settings, env.Transcripts);
        Assert.Equal(MigrationStatus.Migrated, report.Status);
        Assert.True(env.Settings.HasGroqKey);
        Assert.Equal(DictationMode.Shorthand, env.Settings.Persisted.Mode); // existing 2.0 choices kept
    }

    [Fact]
    public async Task Missing_or_unreadable_prototype_state_changes_nothing()
    {
        using var none = Make(json: null);
        Assert.Equal(MigrationStatus.NoPrototypeState, (await none.Migrator.MigrateAsync(none.Settings, none.Transcripts)).Status);

        using var bad = Make(raw: [1, 2, 3, 4]);
        var garbage = await bad.Migrator.MigrateAsync(bad.Settings, bad.Transcripts);
        Assert.NotEqual(MigrationStatus.Migrated, garbage.Status);
        Assert.False(Directory.Exists(bad.Paths.Root));
        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(bad.Source));
    }

    [Fact]
    public void Paths_use_the_new_folder_and_never_the_prototype_folder()
    {
        var p = new HighTemplarPaths(Path.Combine("x", "HighTemplar2"));
        Assert.EndsWith("settings.dat", p.Settings);
        Assert.DoesNotContain("High Templar" + Path.DirectorySeparatorChar, p.Settings);
    }
}

public class DiagnosticsReaderTests
{
    [Fact]
    public void Reads_back_what_the_writer_wrote_newest_first_and_skips_damaged_lines()
    {
        using var dir = new TempDir();
        var clock = new FakeClock();
        var log = new JsonLinesDiagnostics(dir.File("logs"), clock);
        log.Record(new DiagnosticEvent { Timestamp = clock.UtcNow, Kind = DiagnosticKind.SessionStarted });
        log.Record(new DiagnosticEvent { Timestamp = clock.UtcNow.AddSeconds(5), Kind = DiagnosticKind.TakeCompleted, Outcome = TakeOutcome.Held });
        File.AppendAllText(log.CurrentFile(), "{not json\n");
        var read = new DiagnosticsReader(dir.File("logs")).Recent(10);
        Assert.Equal(2, read.Count);
        Assert.Equal(DiagnosticKind.TakeCompleted, read[0].Kind);
    }

    [Fact]
    public void A_missing_folder_gives_an_empty_list() =>
        Assert.Empty(new DiagnosticsReader(Path.Combine(Path.GetTempPath(), "ht-none-" + Guid.NewGuid().ToString("N"))).Recent(5));
}
