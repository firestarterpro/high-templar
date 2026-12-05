namespace HighTemplar.Engine;

public interface ITranscriptStore
{
    /// <summary>Persist (insert or replace by Id). Must be durable on return.</summary>
    Task SaveAsync(Transcript transcript, CancellationToken ct);
    Task<Transcript?> GetAsync(Guid id, CancellationToken ct);
    /// <summary>Newest first.</summary>
    Task<IReadOnlyList<Transcript>> GetRecentAsync(int count, CancellationToken ct);
}

public interface IRecentTranscripts
{
    Task<IReadOnlyList<Transcript>> GetLastThreeAsync(CancellationToken ct);
    Guid? SelectedId { get; }
    Task<Transcript?> SelectAsync(Guid id, CancellationToken ct);
    Task<Transcript?> ChangeModeAsync(Guid id, DictationMode mode, CancellationToken ct);
    Task<Transcript?> RetransformAsync(Guid id, DictationMode? mode, CancellationToken ct);
}

public sealed class RecentTranscripts(ITranscriptStore store, ITransformProvider transform, IClock clock,
    IDictationSettings settings, IDiagnostics? diagnostics = null) : IRecentTranscripts
{
    public Guid? SelectedId { get; private set; }

    public Task<IReadOnlyList<Transcript>> GetLastThreeAsync(CancellationToken ct) => store.GetRecentAsync(3, ct);

    public async Task<Transcript?> SelectAsync(Guid id, CancellationToken ct)
    {
        var t = await store.GetAsync(id, ct);
        if (t is not null) SelectedId = id;
        return t;
    }

    public async Task<Transcript?> ChangeModeAsync(Guid id, DictationMode mode, CancellationToken ct)
    {
        var t = await store.GetAsync(id, ct);
        if (t is null) return null;
        t = t with { Mode = mode };
        await store.SaveAsync(t, ct);
        return t;
    }

    /// <summary>Rewrites from the raw text. Raw is never altered; failure keeps the previous transformed text.</summary>
    public async Task<Transcript?> RetransformAsync(Guid id, DictationMode? mode, CancellationToken ct)
    {
        var t = await store.GetAsync(id, ct);
        if (t is null) return null;
        var m = mode ?? t.Mode;
        if (m == DictationMode.Raw)
        {
            t = t with { Mode = m, TransformedText = null, Status = TranscriptStatus.Transcribed, Reason = ReasonCode.None };
            await store.SaveAsync(t, ct);
            return t;
        }
        var opts = settings.Current;
        var r = await RetryPolicy.ExecuteAsync(c => transform.TransformAsync(new(t.RawText, m, opts.Hints), c), opts.Retry, clock, ct);
        diagnostics?.Record(new ProviderCallEvent(t.Id, clock.UtcNow, transform.Name, "transform", r.Attempts, r.Ok, r.Reason));
        t = r.Ok && !TextRules.IsEmptyTake(r.Value)
            ? t with { Mode = m, TransformedText = r.Value, Status = TranscriptStatus.Transformed, Reason = ReasonCode.None }
            : t with { Mode = m, Status = TranscriptStatus.TransformFailed, Reason = r.Ok ? ReasonCode.TransformIncomplete : r.Reason };
        await store.SaveAsync(t, ct);
        return t;
    }
}

public sealed class InMemoryTranscriptStore : ITranscriptStore
{
    readonly List<Transcript> _items = [];
    readonly object _gate = new();
    public Task SaveAsync(Transcript t, CancellationToken ct)
    {
        lock (_gate)
        {
            int i = _items.FindIndex(x => x.Id == t.Id);
            if (i >= 0) _items[i] = t; else _items.Add(t);
        }
        return Task.CompletedTask;
    }
    public Task<Transcript?> GetAsync(Guid id, CancellationToken ct) { lock (_gate) return Task.FromResult(_items.FirstOrDefault(x => x.Id == id)); }
    public Task<IReadOnlyList<Transcript>> GetRecentAsync(int count, CancellationToken ct)
    {
        lock (_gate) return Task.FromResult<IReadOnlyList<Transcript>>(_items.OrderByDescending(x => x.CreatedAt).Take(count).ToList());
    }
}
