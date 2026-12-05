using System.Globalization;

namespace HighTemplar.Windows.Shell;

public enum InstanceMessageKind { Reveal }

/// <summary>One line on the single-instance pipe: <c>HTSI1 reveal [key=value ...]</c>. Never carries transcript text.</summary>
public sealed record InstanceMessage(InstanceMessageKind Kind, IReadOnlyDictionary<string, string> Args)
{
    public const string Prefix = "HTSI1";
    public const int MaxLength = 256;

    public static InstanceMessage Reveal(string? transcriptId = null)
    {
        var args = new Dictionary<string, string>();
        if (!string.IsNullOrEmpty(transcriptId)) args["transcript"] = transcriptId;
        return new(InstanceMessageKind.Reveal, args);
    }

    public string Serialize()
    {
        var parts = new List<string> { Prefix, Kind.ToString().ToLowerInvariant() };
        foreach (var (k, v) in Args.OrderBy(a => a.Key, StringComparer.Ordinal)) parts.Add($"{k}={v}");
        return string.Join(' ', parts);
    }

    public static bool TryParse(string? line, out InstanceMessage message)
    {
        message = null!;
        if (line is null || line.Length == 0 || line.Length > MaxLength) return false;
        var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts[0] != Prefix) return false;
        if (!string.Equals(parts[1], "reveal", StringComparison.OrdinalIgnoreCase)) return false;
        var args = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in parts.Skip(2))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0 || eq == part.Length - 1) return false;
            string key = part[..eq].ToLower(CultureInfo.InvariantCulture), value = part[(eq + 1)..];
            if (!key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) return false;
            if (!args.TryAdd(key, value)) return false;
        }
        message = new InstanceMessage(InstanceMessageKind.Reveal, args);
        return true;
    }
}
