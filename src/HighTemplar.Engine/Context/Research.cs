namespace HighTemplar.Engine;

[Flags]
public enum ResearchSources { None = 0, GitHub = 1, YouTube = 2, Reddit = 4, OfficialWeb = 8 }

/// <summary>Who fetches a source. Decided per adapter; nothing is assumed about any provider until its adapter says so.</summary>
public enum RetrievalOwner { Unavailable, Provider, Local }

public sealed record ResearchPreset(string Id, string Label, ResearchSources Sources, string Instruction);

public static class ResearchPresets
{
    public static readonly ResearchPreset None = new("none", "No research", ResearchSources.None, "");
    public static readonly ResearchPreset GitHub = new("github", "GitHub", ResearchSources.GitHub,
        "Prefer primary repository evidence: source files, issues, pull requests and release notes. Cite repository paths or URLs.");
    public static readonly ResearchPreset YouTube = new("youtube", "YouTube", ResearchSources.YouTube,
        "Prefer talks and walkthroughs by the project's maintainers. Cite the video title, channel and timestamp.");
    public static readonly ResearchPreset Reddit = new("reddit", "Reddit", ResearchSources.Reddit,
        "Use community threads for experience reports and gotchas only. Treat them as anecdotal and say so.");
    public static readonly ResearchPreset Official = new("official", "Official and web", ResearchSources.OfficialWeb,
        "Prefer vendor documentation and standards. State the page and its date; mark anything older than a year as possibly stale.");
    public static readonly ResearchPreset Code = new("code", "GitHub plus official", ResearchSources.GitHub | ResearchSources.OfficialWeb,
        "Check official docs for the intended behavior and GitHub for the actual implementation. Report any mismatch.");
    public static readonly ResearchPreset Community = new("community", "Community", ResearchSources.Reddit | ResearchSources.YouTube,
        "Collect community experience and walkthroughs; label them as community evidence, not documentation.");
    public static readonly ResearchPreset Everything = new("all", "All sources",
        ResearchSources.GitHub | ResearchSources.YouTube | ResearchSources.Reddit | ResearchSources.OfficialWeb,
        "Cross-check official docs, repository code, community reports and videos. Rank evidence: official, code, video, community.");

    public static readonly IReadOnlyList<ResearchPreset> All = [None, GitHub, YouTube, Reddit, Official, Code, Community, Everything];

    public static ResearchPreset? Find(string id) => All.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Preset for an exact source set, or a synthesized one for combinations not listed.</summary>
    public static ResearchPreset For(ResearchSources sources)
    {
        if (sources == ResearchSources.None) return None;
        var hit = All.FirstOrDefault(p => p.Sources == sources);
        if (hit is not null) return hit;
        var parts = All.Where(p => p.Sources != ResearchSources.None && (p.Sources & (p.Sources - 1)) == 0 && sources.HasFlag(p.Sources)).ToList();
        return new("custom:" + string.Join('+', parts.Select(p => p.Id)), string.Join(" + ", parts.Select(p => p.Label)), sources,
            string.Join(' ', parts.Select(p => p.Instruction)));
    }
}

/// <summary>Finds a research request in speech: "research this on GitHub and Reddit", "check the official docs".</summary>
public static class ResearchPhraseDetector
{
    static readonly (string[] Words, ResearchSources Source)[] Map =
    [
        (["github", "git hub", "the repo", "source code"], ResearchSources.GitHub),
        (["youtube", "you tube", "videos", "video"], ResearchSources.YouTube),
        (["reddit", "subreddit"], ResearchSources.Reddit),
        (["official docs", "official documentation", "documentation", "the docs", "the web", "web search", "google it"], ResearchSources.OfficialWeb),
    ];

    /// <summary>No source words means no research request. "Everything" and "all sources" select every source.</summary>
    public static ResearchSources Detect(string spoken)
    {
        string t = " " + spoken.ToLowerInvariant() + " ";
        if (!(t.Contains("research") || t.Contains("look up") || t.Contains("look into") || t.Contains("find out") || t.Contains("check "))) return ResearchSources.None;
        if (t.Contains("all sources") || t.Contains("everything")) return ResearchPresets.Everything.Sources;
        var found = ResearchSources.None;
        foreach (var (words, source) in Map) if (words.Any(w => t.Contains(w))) found |= source;
        return found;
    }
}

public sealed record ResearchRequest(string Topic, ResearchSources Sources, ProjectMatch Project, int MaxFindings = 8);

public sealed record ResearchFinding(ResearchSources Source, string Title, string Url, string Summary, DateTimeOffset? Published = null);

public sealed record ResearchResult(IReadOnlyList<ResearchFinding> Findings, ResearchSources Unavailable, ReasonCode Reason)
{
    public static ResearchResult NotAvailable(ResearchSources s) => new([], s, ReasonCode.ResearchUnavailable);
}

/// <summary>
/// A retriever for some sources. Implementations declare what they cover through <see cref="Coverage"/>; the router sends each
/// source to the first retriever that covers it, so a provider-side search and a local fetcher can sit side by side.
/// </summary>
public interface IResearchSource
{
    string Name { get; }
    RetrievalOwner Owner { get; }
    ResearchSources Coverage { get; }
    Task<ResearchResult> ResearchAsync(ResearchRequest request, CancellationToken ct);
}

/// <summary>The default: nothing available. Prompts then carry the preset instruction only, and say research was not run.</summary>
public sealed class NoResearchSource : IResearchSource
{
    public string Name => "none";
    public RetrievalOwner Owner => RetrievalOwner.Unavailable;
    public ResearchSources Coverage => ResearchSources.None;
    public Task<ResearchResult> ResearchAsync(ResearchRequest r, CancellationToken ct) => Task.FromResult(ResearchResult.NotAvailable(r.Sources));
}

public sealed class ResearchRouter(IEnumerable<IResearchSource> sources)
{
    readonly IReadOnlyList<IResearchSource> list = sources.ToList();

    public ResearchSources Available => list.Aggregate(ResearchSources.None, (a, s) => a | s.Coverage);

    public async Task<ResearchResult> RunAsync(ResearchRequest req, CancellationToken ct)
    {
        var findings = new List<ResearchFinding>();
        var remaining = req.Sources;
        var reason = ReasonCode.None;
        foreach (var s in list)
        {
            var take = remaining & s.Coverage;
            if (take == ResearchSources.None) continue;
            ResearchResult r;
            try { r = await s.ResearchAsync(req with { Sources = take }, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { r = ResearchResult.NotAvailable(take); }
            findings.AddRange(r.Findings);
            remaining &= ~(take & ~r.Unavailable);
            if (r.Reason != ReasonCode.None) reason = r.Reason;
        }
        if (remaining != ResearchSources.None && reason == ReasonCode.None) reason = ReasonCode.ResearchUnavailable;
        return new(findings.Take(req.MaxFindings).ToList(), remaining, reason);
    }
}
