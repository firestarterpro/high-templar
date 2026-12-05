namespace HighTemplar.Engine;

/// <summary>
/// Builds project records from the owner's registry files (<c>stacks-attacks/index/sources/proj-*.md</c>): simple <c>key: value</c> lines at
/// the top of each file. Pure text in, records out; callers read the files. Only registry facts are used (name, aliases, repo,
/// purpose, app label); local paths are deliberately dropped because nothing in the prompt layer needs them.
/// </summary>
public static class RegistryImporter
{
    public static ProjectRecord? ParseProject(string markdown)
    {
        var f = Fields(markdown);
        if (!f.TryGetValue("name", out string? name) || string.IsNullOrWhiteSpace(name)) return null;
        if (f.TryGetValue("kind", out string? kind) && !kind.Equals("project", StringComparison.OrdinalIgnoreCase)) return null;
        string id = f.GetValueOrDefault("id") is { Length: > 0 } i ? i : Slug(name);
        var aliases = Split(f.GetValueOrDefault("aliases")).Append(f.GetValueOrDefault("subname") ?? "").Where(a => a.Length > 0)
            .Concat(Spoken(name)).Distinct(StringComparer.OrdinalIgnoreCase).Where(a => !a.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        var repos = Split(f.GetValueOrDefault("github_repo")).ToList();
        string? purpose = f.GetValueOrDefault("purpose");
        return new(id, name.Trim(), aliases, repos, [], [], purpose is { Length: > 0 } ? Trim(purpose, 160) : null);
    }

    /// <summary>One file per project; unreadable or non-project files are skipped and counted.</summary>
    public static (ProjectCatalogSnapshot Snapshot, int Skipped) BuildSnapshot(IEnumerable<string> files, DateTimeOffset now)
    {
        var projects = new List<ProjectRecord>();
        int skipped = 0;
        foreach (string text in files)
        {
            var p = ParseProject(text);
            if (p is null) skipped++; else projects.Add(p);
        }
        return (new(ProjectCatalogSnapshot.CurrentVersion, now, projects.DistinctBy(p => p.Id).ToList()), skipped);
    }

    static Dictionary<string, string> Fields(string md)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in md.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.StartsWith("## ") || (d.Count > 0 && line.StartsWith("# "))) break;
            int c = line.IndexOf(':');
            if (c <= 0 || line.StartsWith('-') || line.StartsWith(' ') || line.StartsWith('#')) continue;
            string key = line[..c].Trim(), value = line[(c + 1)..].Trim();
            if (key.Length > 0 && key.All(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-') && !d.ContainsKey(key)) d[key] = value;
        }
        return d;
    }

    static IEnumerable<string> Split(string? s) =>
        (s ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(x => x.Length > 0);

    /// <summary>Spoken variants of a name: lowercase, hyphens and punctuation to spaces.</summary>
    static IEnumerable<string> Spoken(string name)
    {
        string v = new string(name.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ').ToArray());
        v = string.Join(' ', v.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (v.Length >= 3) yield return v;
    }

    static string Slug(string name) => "proj-" + string.Join('-', Spoken(name).FirstOrDefault()?.Split(' ') ?? ["unknown"]);

    static string Trim(string s, int max) => s.Length <= max ? s : s[..max].TrimEnd() + "…";
}
