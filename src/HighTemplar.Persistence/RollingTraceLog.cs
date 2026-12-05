namespace HighTemplar.Persistence;

/// <summary>
/// Small line log for traces that must never cost the app anything: one lock around every write, the directory created on demand,
/// and a size cap. When the next line would take the file past the cap, the current file becomes the single backup
/// (<c>name.1.ext</c>, replacing the previous backup) and a fresh file starts, so disk use stays near twice the cap.
/// <see cref="Write"/> never throws; failures are only counted.
/// </summary>
public sealed class RollingTraceLog(string path, long maxBytes = RollingTraceLog.DefaultMaxBytes)
{
    public const long DefaultMaxBytes = 1024 * 1024;
    readonly object gate = new();
    int writeFailures;

    public string Path => path;
    public string BackupPath => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path) ?? "",
        System.IO.Path.GetFileNameWithoutExtension(path) + ".1" + System.IO.Path.GetExtension(path));
    public int WriteFailures { get { lock (gate) return writeFailures; } }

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
                    if (info.Exists && info.Length > 0 && info.Length + System.Text.Encoding.UTF8.GetByteCount(text) > maxBytes)
                        File.Move(path, BackupPath, overwrite: true);
                    File.AppendAllText(path, text);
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
