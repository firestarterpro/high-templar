using System.Text.Json;
using System.Text.RegularExpressions;

namespace HighTemplar.Engine;

/// <summary>One project the owner works on. Comes from the Storage Index catalog export, never from this repository.</summary>
public sealed record ProjectRecord(string Id, string Name, IReadOnlyList<string> Aliases, IReadOnlyList<string> Repos,
    IReadOnlyList<string> Topics, IReadOnlyList<string> Apps, string? Summary = null);

/// <summary>
/// Sanitized, local-only export of project facts. Storage Index owns the catalog; High Templar reads this snapshot and never
/// opens catalog.sqlite or touches personal inventory rows. Format version 1.
/// </summary>
public sealed record ProjectCatalogSnapshot(int Version, DateTimeOffset Generated, IReadOnlyList<ProjectRecord> Projects)
{
    public const int CurrentVersion = 1;
    public static readonly ProjectCatalogSnapshot Empty = new(CurrentVersion, default, []);

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Strict loader: unknown future versions and malformed files yield <see cref="Empty"/> with a reason, never an exception.</summary>
    public static (ProjectCatalogSnapshot Snapshot, ReasonCode Reason) Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return (Empty, ReasonCode.None);
        try
        {
            var s = JsonSerializer.Deserialize<ProjectCatalogSnapshot>(json, Json);
            if (s is null || s.Version != CurrentVersion || s.Projects is null) return (Empty, ReasonCode.InvalidSettings);
            return (s, ReasonCode.None);
        }
        catch (JsonException) { return (Empty, ReasonCode.InvalidSettings); }
    }
}

public interface IProjectCatalog { ProjectCatalogSnapshot Current { get; } }

public sealed class StaticProjectCatalog(ProjectCatalogSnapshot snapshot) : IProjectCatalog
{
    public ProjectCatalogSnapshot Current { get; set; } = snapshot;
}

public enum ProjectMatchKind { None, Name, Alias, Repo, Topic, App, Sticky }

public sealed record ProjectMatch(ProjectRecord? Project, ProjectMatchKind Kind, double Confidence)
{
    public static readonly ProjectMatch None = new(null, ProjectMatchKind.None, 0);
    public bool Found => Project is not null;
}

/// <summary>
/// Works out which project the speech is about. Spoken names beat the app in front; the previous project stays current for a
/// short time so a follow-up take without a name keeps its context. Pure and deterministic: callers pass the clock time.
/// </summary>
public sealed partial class ProjectRecognizer(IProjectCatalog catalog, TimeSpan? stickyFor = null)
{
    readonly TimeSpan sticky = stickyFor ?? TimeSpan.FromMinutes(10);
    ProjectRecord? last;
    DateTimeOffset lastAt;

    [GeneratedRegex(@"[\p{L}\p{N}_]+")]
    private static partial Regex Word();

    static string Norm(string s) => string.Join(' ', Word().Matches(s).Select(m => m.Value.ToLowerInvariant()));

    static bool HasPhrase(string normText, string phrase)
    {
        string p = Norm(phrase);
        return p.Length >= 3 && (" " + normText + " ").Contains(" " + p + " ");
    }

    public ProjectMatch Recognize(string spoken, string targetApp, DateTimeOffset now)
    {
        string text = Norm(spoken);
        ProjectMatch best = ProjectMatch.None;
        foreach (var p in catalog.Current.Projects)
        {
            ProjectMatch m =
                HasPhrase(text, p.Name) ? new(p, ProjectMatchKind.Name, 0.95)
                : p.Aliases.Any(a => HasPhrase(text, a)) ? new(p, ProjectMatchKind.Alias, 0.9)
                : p.Repos.Any(r => HasPhrase(text, r.Split('/').Last())) ? new(p, ProjectMatchKind.Repo, 0.85)
                : p.Topics.Count(t => HasPhrase(text, t)) is var n and > 0 ? new(p, ProjectMatchKind.Topic, Math.Min(0.7, 0.4 + 0.15 * n))
                : targetApp.Length > 0 && p.Apps.Contains(targetApp, StringComparer.OrdinalIgnoreCase) ? new(p, ProjectMatchKind.App, 0.4)
                : ProjectMatch.None;
            if (m.Confidence > best.Confidence) best = m;
        }
        if (best.Found && best.Kind != ProjectMatchKind.App) { last = best.Project; lastAt = now; return best; }
        if (last is not null && now - lastAt <= sticky && catalog.Current.Projects.Any(p => p.Id == last.Id))
            return new(last, ProjectMatchKind.Sticky, 0.5);
        if (best.Found) { last = best.Project; lastAt = now; }
        return best;
    }

    public void Reset() { last = null; }
}

/// <summary>Vocabulary terms for providers, taken from the catalog: project names, aliases and repository names.</summary>
public sealed class CatalogVocabularyProvider(IProjectCatalog catalog) : ICustomVocabularyProvider
{
    public IReadOnlyList<VocabularyTerm> Terms(string? project = null)
    {
        var list = catalog.Current.Projects.AsEnumerable();
        if (project is not null) list = list.Where(p => p.Id == project || p.Name.Equals(project, StringComparison.OrdinalIgnoreCase));
        var terms = new List<VocabularyTerm>();
        foreach (var p in list)
        {
            terms.Add(new(p.Name, p.Aliases, "storage-index"));
            foreach (string r in p.Repos) terms.Add(new(r.Split('/').Last(), [], "storage-index"));
        }
        return terms;
    }
}

/// <summary>Merges vocabulary sources; the first source wins on duplicate canonical terms.</summary>
public sealed class CompositeVocabularyProvider(params ICustomVocabularyProvider[] sources) : ICustomVocabularyProvider
{
    public IReadOnlyList<VocabularyTerm> Terms(string? project = null) =>
        sources.SelectMany(s => s.Terms(project)).GroupBy(t => t.Canonical, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
}

public enum ContextKind { ProjectSummary, RepoFact, Topic, Glossary, Clipboard, ResearchFinding }

public sealed record ContextItem(ContextKind Kind, string Text, string Source, int Priority = 0);

public sealed record ContextQuery(string Spoken, ProjectMatch Project, DictationMode Mode, int TokenBudget);

/// <summary>Anything that can offer context for a prompt. Storage Index is one source; research providers are another.</summary>
public interface IContextSource
{
    string Name { get; }
    Task<IReadOnlyList<ContextItem>> RetrieveAsync(ContextQuery query, CancellationToken ct);
}

/// <summary>Project facts from the Storage Index snapshot. Read-only.</summary>
public sealed class StorageIndexContextSource : IContextSource
{
    public StorageIndexContextSource(IProjectCatalog catalog) => ArgumentNullException.ThrowIfNull(catalog);

    public string Name => "storage-index";

    public Task<IReadOnlyList<ContextItem>> RetrieveAsync(ContextQuery q, CancellationToken ct)
    {
        var items = new List<ContextItem>();
        if (q.Project.Project is { } p)
        {
            items.Add(new(ContextKind.ProjectSummary, p.Summary is { Length: > 0 } s ? $"{p.Name}: {s}" : $"Project: {p.Name}", Name, 10));
            foreach (string r in p.Repos) items.Add(new(ContextKind.RepoFact, $"repo: {r}", Name, 5));
            if (p.Topics.Count > 0) items.Add(new(ContextKind.Topic, "topics: " + string.Join(", ", p.Topics), Name, 2));
        }
        return Task.FromResult<IReadOnlyList<ContextItem>>(items);
    }
}

public static class VocabularyHintMerger
{
    /// <summary>Settings hints first (the owner's own), then catalog terms, deduped and capped. Providers degrade with long lists.</summary>
    public static IReadOnlyList<string> Merge(IEnumerable<string> settingsHints, ICustomVocabularyProvider provider, string? project = null, int max = 100) =>
        settingsHints.Concat(GlossaryVocabularyProvider.ToHints(provider.Terms(project), max)).Where(h => h.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(max).ToList();
}
