using HighTemplar.Engine;

namespace HighTemplar.Persistence;

/// <summary>
/// Protected transcript history. Anything older than the retention window is dropped, but the newest three are always kept
/// (directive section 7: at least the last three stay available to every control surface).
/// </summary>
public sealed class ProtectedTranscriptStore(ProtectedFile file, IClock clock, TimeSpan? retention = null) : ITranscriptHistoryStore
{
    sealed record Document(int Version, List<Transcript> Items);

    readonly SemaphoreSlim gate = new(1, 1);
    readonly TimeSpan retention = retention ?? TimeSpan.FromHours(48);
    List<Transcript>? items;

    /// <summary>How many of the newest takes are always kept, whatever their age. Never below the recent-takes capacity.</summary>
    public int RetentionCount { get; set; } = RecentTranscripts.Capacity;
    /// <summary>Audio is never stored by this store; the flag stays false unless a future audio store is added and enabled by the owner.</summary>
    public bool RetainAudio => false;

    List<Transcript> Load() => items ??= file.Read<Document>()?.Items ?? [];

    public async Task SaveAsync(Transcript transcript, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var list = Load();
            int at = list.FindIndex(t => t.Id == transcript.Id);
            if (at >= 0) list[at] = transcript; else list.Add(transcript);
            list.Sort((a, b) => b.Captured.CompareTo(a.Captured));
            var cutoff = clock.UtcNow - retention;
            for (int i = list.Count - 1; i >= Math.Max(RetentionCount, RecentTranscripts.Capacity); i--)
                if (list[i].Captured < cutoff) list.RemoveAt(i);
            file.Write(new Document(1, list));
        }
        finally { gate.Release(); }
    }

    public async Task ClearAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { Load().Clear(); file.Write(new Document(1, [])); }
        finally { gate.Release(); }
    }

    public async Task<Transcript?> GetAsync(Guid id, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { return Load().FirstOrDefault(t => t.Id == id); }
        finally { gate.Release(); }
    }

    public async Task<IReadOnlyList<Transcript>> RecentAsync(int count, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { return Load().OrderByDescending(t => t.Captured).Take(count).ToList(); }
        finally { gate.Release(); }
    }

    public async Task<int> CountAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { return Load().Count; }
        finally { gate.Release(); }
    }
}
