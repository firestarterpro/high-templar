using System.Text.Json;
using HighTemplar.Engine;

namespace HighTemplar.Persistence;

public enum MigrationStatus { NoPrototypeState, AlreadyMigrated, DestinationNotEmpty, SourceUnreadable, DryRun, Migrated }

public sealed record MigrationReport(MigrationStatus Status, int Transcripts, int Preferences, bool GroqKeyCarried, bool OpenAiKeySkipped, string Message);

/// <summary>
/// Explicit, one-way, read-only migration from the prototype's protected state. The source file is only ever opened for reading:
/// never modified, moved or deleted, so the prototype stays fully usable and the migration is reversible by simply deleting the new folder.
/// The marker records counts only. Prototype OpenAI settings are not carried (2.0 uses no paid services).
/// </summary>
public sealed class PrototypeStateMigrator(IBlobProtector protector, HighTemplarPaths paths, string prototypePath, IClock clock)
{
    public Task<MigrationReport> PreviewAsync(CancellationToken ct = default) => RunAsync(null, null, ct);

    public Task<MigrationReport> MigrateAsync(ProtectedSettingsStore settings, ProtectedTranscriptStore transcripts, CancellationToken ct = default) =>
        RunAsync(settings, transcripts, ct);

    async Task<MigrationReport> RunAsync(ProtectedSettingsStore? settings, ProtectedTranscriptStore? transcripts, CancellationToken ct)
    {
        if (File.Exists(paths.MigrationMarker))
            return new(MigrationStatus.AlreadyMigrated, 0, 0, false, false, "Already migrated; nothing changed.");
        if (!File.Exists(prototypePath))
            return new(MigrationStatus.NoPrototypeState, 0, 0, false, false, "No prototype state found.");
        // A 2.0 settings file that holds no key is only defaults (an earlier launch wrote it): it must not block carrying the key over.
        if (settings is { Exists: true, HasGroqKey: true } || File.Exists(paths.Transcripts))
            return new(MigrationStatus.DestinationNotEmpty, 0, 0, false, false, "2.0 state already exists; migration will not overwrite it.");

        JsonElement root;
        try
        {
            byte[] encrypted;
            using (var stream = new FileStream(prototypePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var memory = new MemoryStream())
            {
                await stream.CopyToAsync(memory, ct);
                encrypted = memory.ToArray();
            }
            byte[] json = protector.Unprotect(encrypted);
            try { using var doc = JsonDocument.Parse(json); root = doc.RootElement.Clone(); }
            finally { Array.Clear(json); }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new(MigrationStatus.SourceUnreadable, 0, 0, false, false, $"Prototype state could not be read ({e.GetType().Name}). Nothing was changed.");
        }

        var (converted, prefs, history) = Convert(root);
        bool hadOpenAi = root.TryGetProperty("OpenAIKey", out var oa) && oa.ValueKind == JsonValueKind.String && oa.GetString()!.Length > 0;
        var report = new MigrationReport(settings is null ? MigrationStatus.DryRun : MigrationStatus.Migrated, history.Count, prefs.Count,
            converted.GroqApiKey.Length > 0, hadOpenAi, "Prototype state read; the original file was not modified.");
        if (settings is null || transcripts is null) return report;

        if (settings.Exists) settings.Update(p => p with { GroqApiKey = converted.GroqApiKey }); // keep the 2.0 choices already made, add only the key
        else settings.Update(_ => converted);
        foreach (var t in history.OrderBy(t => t.Captured)) await transcripts.SaveAsync(t, ct);
        Directory.CreateDirectory(paths.Root);
        File.WriteAllText(paths.MigrationMarker, JsonSerializer.Serialize(new
        {
            version = 1, migratedAt = clock.UtcNow, transcripts = history.Count, preferences = prefs.Count, source = "prototype-state.dat"
        }));
        return report;
    }

    static (PersistedSettings Settings, List<Preference> Prefs, List<Transcript> History) Convert(JsonElement r)
    {
        int Int(string n, int d) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : d;
        bool Bool(string n, bool d) => r.TryGetProperty(n, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : d;
        string Str(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        var prefs = new List<Preference>();
        if (r.TryGetProperty("Preferences", out var pa) && pa.ValueKind == JsonValueKind.Array)
            foreach (var p in pa.EnumerateArray())
            {
                if (!p.TryGetProperty("Value", out var val) || val.ValueKind != JsonValueKind.String) continue;
                prefs.Add(new Preference(
                    p.TryGetProperty("Id", out var id) && id.TryGetGuid(out var g) ? g : Guid.NewGuid(),
                    (PreferenceKind)(p.TryGetProperty("Kind", out var k) && k.ValueKind == JsonValueKind.Number ? k.GetInt32() : 0),
                    p.TryGetProperty("Input", out var i) ? i.GetString() ?? "" : "",
                    val.GetString()!,
                    p.TryGetProperty("Scope", out var sc) ? sc.GetString() ?? "" : "",
                    p.TryGetProperty("Count", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : 1,
                    p.TryGetProperty("Pinned", out var pin) && pin.ValueKind == JsonValueKind.True));
            }

        var history = new List<Transcript>();
        if (r.TryGetProperty("History", out var ha) && ha.ValueKind == JsonValueKind.Array)
            foreach (var h in ha.EnumerateArray())
            {
                string raw = h.TryGetProperty("Raw", out var rv) && rv.ValueKind == JsonValueKind.String ? rv.GetString()! : "";
                if (TextHygiene.Check(raw) != ReasonCode.None) continue;
                var mode = DictationMode.Clean;
                string? transformed = null;
                if (h.TryGetProperty("Versions", out var vs) && vs.ValueKind == JsonValueKind.Array && vs.GetArrayLength() > 0)
                {
                    var last = vs[vs.GetArrayLength() - 1];
                    if (last.TryGetProperty("Mode", out var m) && m.ValueKind == JsonValueKind.Number) mode = ModeCatalog.Canonical((DictationMode)m.GetInt32());
                    if (mode != DictationMode.Raw && last.TryGetProperty("Text", out var tx) && tx.ValueKind == JsonValueKind.String
                        && TextHygiene.IsInsertable(tx.GetString()) && tx.GetString() != raw) transformed = tx.GetString();
                }
                Guid id = h.TryGetProperty("Id", out var hid) && hid.TryGetGuid(out var hg) ? hg : Guid.NewGuid();
                history.Add(new Transcript
                {
                    Id = id, TakeId = id, RawText = raw, TransformedText = transformed, Mode = mode,
                    Captured = h.TryGetProperty("Captured", out var cap) && cap.TryGetDateTimeOffset(out var when) ? when : DateTimeOffset.UnixEpoch,
                    Transform = transformed is not null ? TransformOutcome.Succeeded : mode == DictationMode.Raw ? TransformOutcome.Skipped : TransformOutcome.NotAttempted,
                    TargetApp = h.TryGetProperty("App", out var app) ? app.GetString() ?? "" : ""
                });
            }

        int shortcut = Int("Shortcut", 120);
        var settings = new PersistedSettings
        {
            Style = Bool("Continuous", true) ? RecordingStyle.HandsFree : RecordingStyle.Tap,
            SilenceStop = Bool("SilenceStop", true), PauseMs = Int("PauseMs", 1600), HardEndMs = Int("HardEndMs", 45000),
            IdleStopMs = Int("IdleStopMs", 60000), GuardMs = Int("GuardMs", 1000), Sensitivity = Int("Sensitivity", 88),
            InputDevice = Str("InputDevice"), Mode = ModeCatalog.Canonical((DictationMode)Math.Clamp(Int("Last", 1), 0, 7)), AutoMode = Bool("Auto", true),
            Learning = (LearningLevel)Math.Clamp(Int("Learning", 3), 0, 3), UseOffline = Bool("UseOffline", false),
            Shortcut = shortcut is >= 112 and <= 135 ? $"F{shortcut - 111}" : $"VK_{shortcut}",
            GroqApiKey = Str("Key"), Sounds = Bool("Sounds", true), EmojiEnabled = Bool("EmojiEnabled", false),
            Preferences = prefs
        };
        return (settings, prefs, history);
    }
}
