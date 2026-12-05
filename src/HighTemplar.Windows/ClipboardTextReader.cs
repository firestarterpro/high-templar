using HighTemplar.Engine;

namespace HighTemplar.Windows;

/// <summary>Reads the text clipboard for modes that declare clipboard use. Text only, bounded retries, never waits on the UI thread.</summary>
public sealed class ClipboardTextReader(ClipboardAccess clipboard) : IClipboardReader
{
    public Task<string?> ReadTextAsync(CancellationToken ct) => Task.Run(() => clipboard.TryRead(), ct);
}
