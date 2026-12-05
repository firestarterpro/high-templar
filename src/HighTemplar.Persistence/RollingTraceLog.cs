namespace HighTemplar.Persistence;

/// <summary>
/// Small line log for traces that must never cost the app anything: one lock around every write, the directory created on demand,
/// and a size cap. When the next line would take the file past the cap, the current file becomes the single backup
/// (<c>name.1.ext</c>, replacing the previous backup) and a fresh file starts, so disk use stays near twice the cap.
/// <see cref="Write"/> never throws; failures are only counted. A rotation that fails (the backup is held open by an indexer or a scanner)
/// never stops logging: the line is appended to the live file anyway, which is truncated instead if it has grown past twice the cap.
/// </summary>
/// <param name="rotate">Moves the live file to the backup. Replaceable so a test can make it fail; the default overwrites the backup.</param>
public sealed class RollingTraceLog(string path, long maxBytes = RollingTraceLog.DefaultMaxBytes, Action<string, string>? rotate = null)
{
    public const long DefaultMaxBytes = 1024 * 1024;
    readonly object gate = new();
    readonly Action<string, string> move = rotate ?? ((from, to) => File.Move(from, to, overwrite: true));
    int writeFailures, rotationFailures;

    public string Path => path;
    public string BackupPath => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path) ?? "",
        System.IO.Path.GetFileNameWithoutExtension(path) + ".1" + System.IO.Path.GetExtension(path));
    public int WriteFailures { get { lock (gate) return writeFailures; } }
    /// <summary>Rotations that failed; logging continued past each one.</summary>
    public int RotationFailures { get { lock (gate) return rotationFailures; } }

    public void Write(string line)
    {
        try
        {
            string text = line + Environment.NewLine;
            lock (gate)
            {
                try
                {
                    string? directory = System.IO.Path.GetDirectoryName(path);
                    if (directory is { Length: > 0 }) Directory.CreateDirectory(directory);
                    var info = new FileInfo(path);
                    bool truncate = false;
                    if (info.Exists && info.Length > 0 && info.Length + System.Text.Encoding.UTF8.GetByteCount(text) > maxBytes)
                    {
                        try { move(path, BackupPath); }
                        catch (Exception)
                        {
                            rotationFailures++;
                            truncate = info.Length > 2 * maxBytes; // keep appending past the cap while the backup is locked, but never without limit
                        }
                    }
                    if (truncate) File.WriteAllText(path, text); else File.AppendAllText(path, text);
                }
                catch (Exception) { writeFailures++; }
            }
        }
        catch (Exception) { /* never throw into the caller */ }
    }
}

/// <summary>Writes the one-line reason the optional surface endpoint could not start, creating the logs folder first.</summary>
public static class StartupErrorLog
{
    public static bool TryWrite(string logsDirectory, string fileName, string text)
    {
        try
        {
            Directory.CreateDirectory(logsDirectory);
            File.WriteAllText(System.IO.Path.Combine(logsDirectory, fileName), text);
            return true;
        }
        catch (Exception) { return false; }
    }
}
