using System.Text.Json;
using HighTemplar.Engine;

namespace HighTemplar.Persistence;

/// <summary>
/// The glossary lives in a protected local file and is never committed. A starter file can be generated from the project registry
/// (see the Copilot brief) and imported as plain JSON with <see cref="Import"/>.
/// </summary>
public sealed class ProtectedGlossaryStore(ProtectedFile file) : IGlossarySource
{
    readonly object gate = new();
    Glossary? cached;

    public Glossary Current { get { lock (gate) return cached ??= file.Read<Glossary>() ?? Glossary.Empty; } }

    public void Save(Glossary glossary) { lock (gate) { file.Write(glossary); cached = glossary; } }

    /// <summary>Import the generator's JSON (an array of entries) into the protected store. Returns the entry count.</summary>
    public int Import(string json)
    {
        var entries = JsonSerializer.Deserialize<List<GlossaryEntry>>(json, Json.Options) ?? [];
        Save(new Glossary(entries));
        return entries.Count;
    }
}

/// <summary>Counts only (no text). Plain JSON so the cap meter survives restarts.</summary>
public sealed class JsonUsageStore(string path)
{
    public IReadOnlyList<UsageDay> Load()
    {
        try { return JsonSerializer.Deserialize<List<UsageDay>>(File.ReadAllText(path), Json.Options) ?? []; }
        catch (Exception) { return []; }
    }

    public void Save(IReadOnlyList<UsageDay> days)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(days, Json.Options));
            File.Move(temp, path, true);
        }
        catch (Exception) { /* metering must never break dictation */ }
    }
}
