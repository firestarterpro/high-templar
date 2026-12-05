using System.Text.Json;
using HighTemplar.Engine;

namespace HighTemplar.Persistence;

/// <summary>
/// JSON-lines writer for <see cref="DiagnosticEvent"/>. Safe by construction (the event type has no free-text member).
/// Never throws into the dictation path. Rotates by day and size; it does not delete old logs (deletes go to the Recycle Bin by hand).
/// </summary>
public sealed class JsonLinesDiagnostics(string directory, IClock clock, long maxFileBytes = 5 * 1024 * 1024) : IDiagnostics
{
    readonly object gate = new();
    public int WriteFailures { get; private set; }

    public string CurrentFile()
    {
        string day = clock.UtcNow.ToString("yyyyMMdd");
        string path = Path.Combine(directory, $"diagnostics-{day}.jsonl");
        for (int n = 1; File.Exists(path) && new FileInfo(path).Length >= maxFileBytes; n++)
            path = Path.Combine(directory, $"diagnostics-{day}-{n}.jsonl");
        return path;
    }

    public void Record(DiagnosticEvent e)
    {
        try
        {
            string line = JsonSerializer.Serialize(e, Json.Options);
            lock (gate)
            {
                Directory.CreateDirectory(directory);
                File.AppendAllText(CurrentFile(), line + "\n");
            }
        }
        catch { lock (gate) WriteFailures++; }
    }
}
