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

    /// <summary>
    /// Reads never throw: an unreadable or undecryptable file yields an empty glossary for this read (and is retried on the next one,
    /// since the cause may be transient), so a damaged glossary can never stop a take from being inserted.
    /// </summary>
    public Glossary Current
    {
        get
        {
            lock (gate)
            {
                if (cached is not null) return cached;
                try { return cached = file.Read<Glossary>() ?? Glossary.Empty; }
                catch (Exception) { return Glossary.Empty; }
            }
        }
    }

    public void Save(Glossary glossary) { lock (gate) { file.Write(glossary); cached = glossary; } }

    /// <summary>Import the generator's JSON (an array of entries) into the protected store. Returns the entry count.</summary>
    public int Import(string json)
    {
        var entries = JsonSerializer.Deserialize<List<GlossaryEntry>>(json, Json.Options) ?? [];
        Save(new Glossary(entries));
        return entries.Count;
    }
}

/// <summary>
/// Local project catalog for recognition and prompt context, in a protected file. Fed from the registry files or a Storage Index
/// export; nothing here is committed. Reads never throw: a bad file yields an empty catalog.
/// </summary>
public sealed class ProtectedProjectCatalogStore(ProtectedFile file) : IProjectCatalog
{
    readonly object gate = new();
    ProjectCatalogSnapshot? cached;

    public ProjectCatalogSnapshot Current
    {
        get { lock (gate) { if (cached is not null) return cached; try { cached = file.Read<ProjectCatalogSnapshot>() ?? ProjectCatalogSnapshot.Empty; } catch (Exception) { cached = ProjectCatalogSnapshot.Empty; } return cached; } }
    }

    public void Save(ProjectCatalogSnapshot s) { lock (gate) { file.Write(s); cached = s; } }

    /// <summary>Import a snapshot JSON (Storage Index export). Returns the reason, <see cref="ReasonCode.None"/> on success.</summary>
    public ReasonCode ImportJson(string json)
    {
        var (s, reason) = ProjectCatalogSnapshot.Parse(json);
        if (reason == ReasonCode.None) Save(s);
        return reason;
    }

    /// <summary>Import registry markdown files (one project each). Returns (imported, skipped).</summary>
    public (int Imported, int Skipped) ImportRegistry(IEnumerable<string> files, DateTimeOffset now)
    {
        var (s, skipped) = RegistryImporter.BuildSnapshot(files, now);
        Save(s);
        return (s.Projects.Count, skipped);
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
