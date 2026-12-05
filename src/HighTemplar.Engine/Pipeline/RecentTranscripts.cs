namespace HighTemplar.Engine;

/// <summary>The last-three window shared by every control surface (Command Center, palette, Logi Cool J).</summary>
public sealed class RecentTranscripts(ITranscriptStore store)
{
    public const int Capacity = 3;
    Guid? selected;

    public Guid? SelectedId => selected;

    public async Task<IReadOnlyList<Transcript>> ListAsync(CancellationToken ct = default) =>
        (await store.RecentAsync(Capacity, ct)).Take(Capacity).ToList();

    /// <summary>
    /// Takes available for recovery: up to the history store's retention count (never fewer than <see cref="Capacity"/>). The
    /// last-three window above is unchanged and still drives the control surfaces.
    /// </summary>
    public async Task<IReadOnlyList<Transcript>> RecoveryListAsync(CancellationToken ct = default)
    {
        int n = store is ITranscriptHistoryStore h ? Math.Max(Capacity, h.RetentionCount) : Capacity;
        return (await store.RecentAsync(n, ct)).Take(n).ToList();
    }

    public async Task<IReadOnlyList<TranscriptSummary>> SummariesAsync(CancellationToken ct = default)
    {
        var list = await ListAsync(ct);
        return list.Select((t, i) => new TranscriptSummary(t.Id, t.Captured, t.Mode, t.Transform,
            t.LastInsertion?.Outcome ?? InsertionOutcome.NotAttempted, i + 1, t.IsProtected())).ToList();
    }

    /// <summary>Slot 1 is the newest. Out-of-range slots select nothing.</summary>
    public async Task<Transcript?> SelectSlotAsync(int slot, CancellationToken ct = default)
    {
        var list = await ListAsync(ct);
        if (slot < 1 || slot > list.Count) return null;
        selected = list[slot - 1].Id;
        return list[slot - 1];
    }

    /// <summary>Only a transcript inside the last-three window can be selected by id.</summary>
    public async Task<Transcript?> SelectAsync(Guid id, CancellationToken ct = default)
    {
        var hit = (await ListAsync(ct)).FirstOrDefault(t => t.Id == id);
        if (hit is not null) selected = hit.Id;
        return hit;
    }

    /// <summary>The selected transcript if still in the window, otherwise the newest.</summary>
    public async Task<Transcript?> GetSelectedAsync(CancellationToken ct = default)
    {
        var list = await ListAsync(ct);
        if (selected is { } id && list.FirstOrDefault(t => t.Id == id) is { } hit) return hit;
        selected = list.FirstOrDefault()?.Id;
        return list.FirstOrDefault();
    }
}
