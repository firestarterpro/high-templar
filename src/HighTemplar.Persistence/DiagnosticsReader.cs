using System.Text.Json;
using HighTemplar.Engine;

namespace HighTemplar.Persistence;

/// <summary>Reads recent diagnostic events back for the diagnostics view. Tolerates damaged or half-written lines and never throws.</summary>
public sealed class DiagnosticsReader(string directory)
{
    public string Directory => directory;

    /// <summary>Newest first, at most <paramref name="max"/> events, from the newest files.</summary>
    public IReadOnlyList<DiagnosticEvent> Recent(int max = 200)
    {
        var result = new List<DiagnosticEvent>();
        try
        {
            if (!System.IO.Directory.Exists(directory)) return result;
            var files = new DirectoryInfo(directory).GetFiles("diagnostics-*.jsonl").OrderByDescending(f => f.Name).ToList();
            foreach (var f in files)
            {
                string[] lines;
                try { lines = File.ReadAllLines(f.FullName); } catch { continue; }
                for (int i = lines.Length - 1; i >= 0 && result.Count < max; i--)
                {
                    try { if (JsonSerializer.Deserialize<DiagnosticEvent>(lines[i], Json.Options) is { } e) result.Add(e); } catch { }
                }
                if (result.Count >= max) break;
            }
        }
        catch { }
        return result.OrderByDescending(e => e.Timestamp).ToList();
    }
}
