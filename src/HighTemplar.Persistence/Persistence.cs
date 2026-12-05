using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using HighTemplar.Engine;

namespace HighTemplar.Persistence;

public interface IProtector
{
    byte[] Protect(byte[] data);
    byte[] Unprotect(byte[] data);
}

/// <summary>Current-user DPAPI. Same scope the prototype used (CryptProtectData, no entropy), so old files decrypt.</summary>
public sealed class DpapiProtector : IProtector
{
    public byte[] Protect(byte[] data) => ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
    public byte[] Unprotect(byte[] data) => ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser);
}

/// <summary>Pass-through, for deterministic tests only.</summary>
public sealed class NoProtector : IProtector
{
    public byte[] Protect(byte[] data) => data;
    public byte[] Unprotect(byte[] data) => data;
}

/// <summary>Layout of %LOCALAPPDATA%\HighTemplar2. The root is injectable so tests never touch real user state.</summary>
public sealed class HighTemplarPaths(string root)
{
    public string Root { get; } = root;
    public string Transcripts => Path.Combine(Root, "transcripts.dat");
    public string Settings => Path.Combine(Root, "settings.dat");
    public string LogsDirectory => Path.Combine(Root, "logs");

    public static HighTemplarPaths ForUser()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
        if (!Path.IsPathFullyQualified(local)) throw new InvalidOperationException("Windows did not resolve Local AppData.");
        return new(Path.Combine(local, "HighTemplar2"));
    }

    /// <summary>The prototype's state file. Migration only ever reads it.</summary>
    public static string PrototypeStatePath()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
        return Path.Combine(local, "High Templar", "state.dat");
    }
}

static class Io
{
    public static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = false
    };

    public static void AtomicWrite(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, true);
    }
}

/// <summary>DPAPI-protected, atomically replaced transcript history. Raw text is saved on every SaveAsync.</summary>
public sealed class ProtectedTranscriptStore(HighTemplarPaths paths, IProtector protector, int maxItems = 500) : ITranscriptStore
{
    readonly SemaphoreSlim _lock = new(1, 1);
    List<Transcript>? _items;

    List<Transcript> Load()
    {
        if (_items is not null) return _items;
        if (!File.Exists(paths.Transcripts)) return _items = [];
        var json = protector.Unprotect(File.ReadAllBytes(paths.Transcripts));
        try { return _items = JsonSerializer.Deserialize<List<Transcript>>(json, Io.Json) ?? []; }
        finally { Array.Clear(json); }
    }

    public async Task SaveAsync(Transcript transcript, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var items = Load();
            int i = items.FindIndex(x => x.Id == transcript.Id);
            if (i >= 0) items[i] = transcript; else items.Add(transcript);
            if (items.Count > maxItems)
                items.RemoveRange(0, items.Count - maxItems);
            var json = JsonSerializer.SerializeToUtf8Bytes(items, Io.Json);
            try { Io.AtomicWrite(paths.Transcripts, protector.Protect(json)); }
            finally { Array.Clear(json); }
        }
        finally { _lock.Release(); }
    }

    public async Task<Transcript?> GetAsync(Guid id, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try { return Load().FirstOrDefault(x => x.Id == id); } finally { _lock.Release(); }
    }

    public async Task<IReadOnlyList<Transcript>> GetRecentAsync(int count, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try { return Load().OrderByDescending(x => x.CreatedAt).Take(count).ToList(); } finally { _lock.Release(); }
    }
}

public sealed record AppSettings
{
    public int PauseMs { get; init; } = 1600;
    public int HardEndMs { get; init; } = 45000;
    public int IdleStopMs { get; init; } = 60000;
    public int GuardMs { get; init; } = 1000;
    public int Sensitivity { get; init; } = 88;
    public string InputDevice { get; init; } = "";
    public DictationMode Mode { get; init; } = DictationMode.Clean;
    public RecordingStyle Style { get; init; } = RecordingStyle.Tap;
    public InsertPreference InsertPreference { get; init; } = InsertPreference.InsertRawOnTransformFailure;
    public ClipboardPolicy ClipboardPolicy { get; init; } = ClipboardPolicy.KeepDictatedText;
    public bool UseOffline { get; init; }
    public string Hotkey { get; init; } = "F9";
    public string GroqApiKey { get; init; } = "";

    public DictationOptions ToOptions() => new()
    {
        Segmentation = new SegmentationOptions(PauseMs: PauseMs, HardLimitMs: HardEndMs, IdleStopMs: IdleStopMs, StartupExclusionMs: GuardMs),
        InsertPreference = InsertPreference,
        ClipboardPolicy = ClipboardPolicy,
        Mode = Mode
    };
}

public sealed class ProtectedSettingsStore(HighTemplarPaths paths, IProtector protector)
{
    public AppSettings Load()
    {
        if (!File.Exists(paths.Settings)) return new();
        var json = protector.Unprotect(File.ReadAllBytes(paths.Settings));
        try { return JsonSerializer.Deserialize<AppSettings>(json, Io.Json) ?? new(); } finally { Array.Clear(json); }
    }

    public void Save(AppSettings settings)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(settings, Io.Json);
        try { Io.AtomicWrite(paths.Settings, protector.Protect(json)); } finally { Array.Clear(json); }
    }
}

public sealed record MigrationResult(
    bool Found, AppSettings Settings, IReadOnlyList<Transcript> Transcripts,
    IReadOnlyList<(string Input, string Value, string Scope)> Replacements, IReadOnlyList<string> Warnings);

/// <summary>Read-only migration from the prototype state.dat. Never writes, moves or deletes the source.</summary>
public static class PrototypeMigrator
{
    public static MigrationResult Read(string statePath, IProtector protector, bool includeApiKey = false)
    {
        if (!File.Exists(statePath)) return new(false, new(), [], [], ["No prototype state found."]);
        byte[] raw;
        using (var fs = new FileStream(statePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var ms = new MemoryStream()) { fs.CopyTo(ms); raw = ms.ToArray(); }

        var warnings = new List<string>();
        byte[] json;
        try { json = protector.Unprotect(raw); }
        catch (CryptographicException) { return new(false, new(), [], [], ["Prototype state could not be decrypted for this Windows user."]); }
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            int Int(string n, int d) => r.TryGetProperty(n, out var v) && v.TryGetInt32(out var i) ? i : d;
            bool Bool(string n, bool d) => r.TryGetProperty(n, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : d;
            string Str(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

            var settings = new AppSettings
            {
                PauseMs = Int("PauseMs", 1600),
                HardEndMs = Int("HardEndMs", 45000),
                IdleStopMs = Int("IdleStopMs", 60000),
                GuardMs = Int("GuardMs", 1000),
                Sensitivity = Int("Sensitivity", 88),
                InputDevice = Str("InputDevice"),
                Mode = ToMode(Int("Last", 1)),
                UseOffline = Bool("UseOffline", false),
                Style = Bool("Continuous", true) ? RecordingStyle.HandsFree : RecordingStyle.Tap,
                GroqApiKey = includeApiKey ? Str("Key") : ""
            };

            var transcripts = new List<Transcript>();
            if (r.TryGetProperty("History", out var hist) && hist.ValueKind == JsonValueKind.Array)
                foreach (var e in hist.EnumerateArray())
                {
                    try
                    {
                        string text = e.GetProperty("Raw").GetString() ?? "";
                        if (TextRules.IsEmptyTake(text)) continue;
                        string? transformed = null;
                        var mode = DictationMode.Raw;
                        if (e.TryGetProperty("Versions", out var vs) && vs.ValueKind == JsonValueKind.Array && vs.GetArrayLength() > 0)
                        {
                            var v = vs[vs.GetArrayLength() - 1];
                            mode = ToMode(v.GetProperty("Mode").GetInt32());
                            if (mode != DictationMode.Raw) transformed = v.GetProperty("Text").GetString();
                        }
                        transcripts.Add(new Transcript(
                            e.GetProperty("Id").GetGuid(), e.GetProperty("Captured").GetDateTimeOffset(), mode, text, transformed,
                            transformed is null ? TranscriptStatus.Transcribed : TranscriptStatus.Transformed,
                            TargetProcess: e.TryGetProperty("App", out var a) ? a.GetString() ?? "" : ""));
                    }
                    catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
                    { warnings.Add("Skipped one unreadable history entry."); }
                }

            var replacements = new List<(string, string, string)>();
            if (r.TryGetProperty("Preferences", out var prefs) && prefs.ValueKind == JsonValueKind.Array)
                foreach (var p in prefs.EnumerateArray())
                    if (p.TryGetProperty("Kind", out var k) && k.GetInt32() == 1) // Kind.Replacement
                        replacements.Add((p.GetProperty("Input").GetString() ?? "", p.GetProperty("Value").GetString() ?? "",
                            p.TryGetProperty("Scope", out var s) ? s.GetString() ?? "" : ""));

            return new(true, settings, transcripts, replacements, warnings);
        }
        finally { Array.Clear(json); }
    }

    static DictationMode ToMode(int n) => Enum.IsDefined(typeof(DictationMode), n) ? (DictationMode)n : DictationMode.Clean;
}

/// <summary>JSON-lines diagnostics writer. Events carry no transcript text by construction.</summary>
public sealed class JsonLinesDiagnosticsWriter(string directory, IClock? clock = null) : IDiagnostics
{
    readonly object _gate = new();
    readonly IClock _clock = clock ?? new SystemClock();

    public string CurrentFile => Path.Combine(directory, $"diagnostics-{_clock.UtcNow:yyyyMMdd}.jsonl");

    public void Record(DiagnosticEvent e)
    {
        try
        {
            string line = DiagnosticsJson.Serialize(e);
            lock (_gate)
            {
                Directory.CreateDirectory(directory);
                File.AppendAllText(CurrentFile, line + Environment.NewLine);
            }
        }
        catch (IOException) { /* diagnostics must never break dictation */ }
        catch (UnauthorizedAccessException) { }
    }
}
