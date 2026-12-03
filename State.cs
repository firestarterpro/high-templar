using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HighTemplar;

enum Mode { Raw, Clean, Shorthand, PlainEnglish, Formal, Coding, LlmLowUsage, PromptBuilder }
enum Level { Off, Low, Medium, High }
enum Kind { Vocabulary, Replacement, Formatting, AppMode }

sealed record Variant(Mode Mode, string Text);
sealed record Entry(Guid Id, DateTimeOffset Captured, string App, string Raw, List<Variant> Versions);
sealed record Preference(Guid Id, Kind Kind, string Input, string Value, string Scope, int Count, bool Pinned)
{
    public bool Active => Pinned || Count >= 2;
    public override string ToString() => $"{Kind} · {Value} · {(Scope.Length == 0 ? "All apps" : Scope)} · {(Pinned ? "Pinned" : Active ? "Provisional" : "Learning")}";
}

sealed class State
{
    public bool SilenceStop { get; set; } = true;
    public int PauseMs { get; set; } = 1600;
    public int HardEndMs { get; set; } = 45000;
    public int IdleStopMs { get; set; } = 60000;
    public bool Continuous { get; set; } = true;
    public int GuardMs { get; set; } = 1000;
    public bool Pinned { get; set; }
    public int View { get; set; }
    public bool Sounds { get; set; } = true;
    public bool EmojiEnabled { get; set; } = false;
    public int Sensitivity { get; set; } = 88;
    public string InputDevice { get; set; } = "";
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public Mode Last { get; set; } = Mode.Clean;
    public bool Auto { get; set; } = true;
    public Level Learning { get; set; } = Level.High;
    public Keys Shortcut { get; set; } = Keys.F9;
    public bool UseOffline { get; set; }
    public bool UseOpenAI { get; set; }
    public string OpenAIKey { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public string ActiveKey => UseOpenAI ? OpenAIKey : Key;
    public string Key { get; set; } = "";
    public List<Entry> History { get; set; } = [];
    public List<Preference> Preferences { get; set; } = [];

    public bool Purge(DateTimeOffset now) => History.RemoveAll(e => now - e.Captured >= TimeSpan.FromHours(48)) > 0;

    public IEnumerable<Preference> Relevant(string app, Kind kind) => Preferences
        .Where(p => p.Kind == kind && p.Active && (p.Scope == "" || p.Scope == app))
        .OrderByDescending(p => p.Scope.Length > 0).ThenByDescending(p => p.Pinned).ThenByDescending(p => p.Count);

    public Mode Select(string raw, string app)
    {
        if (!Auto) return Last;
        if (Regex.IsMatch(raw, @"\b(in layman.s terms|plain english)\b", RegexOptions.IgnoreCase)) return Mode.PlainEnglish;
        if (Regex.IsMatch(raw, @"^\s*(build|write|draft|create) (me )?a prompt\b", RegexOptions.IgnoreCase)) return Mode.PromptBuilder;
        var choices = Relevant(app, Kind.AppMode).ToList();
        if (choices.Count > 0 && (choices.Count == 1 || choices[0].Pinned != choices[1].Pinned ||
            choices[0].Scope != choices[1].Scope || choices[0].Count > choices[1].Count) &&
            Enum.TryParse<Mode>(choices[0].Value, out var mode)) return mode;
        if (Regex.IsMatch(raw, @"\b(stack trace|pull request|git commit|unit test|function signature)\b", RegexOptions.IgnoreCase))
            return Mode.Coding;
        return Last;
    }

    public void Observe(Kind kind, string input, string value, string scope, bool teach = false)
    {
        if (Learning == Level.Off || !teach && Learning == Level.Low) return;
        input = input.Trim();
        value = value.Trim();
        if (value.Length is 0 or > 150 || input.Length > 150) return;
        int index = Preferences.FindIndex(p => p.Kind == kind && p.Scope == scope &&
            p.Input.Equals(input, StringComparison.OrdinalIgnoreCase) && p.Value.Equals(value, StringComparison.OrdinalIgnoreCase));
        int weight = Learning == Level.High && kind is Kind.Replacement or Kind.AppMode ? 2 : 1;
        if (index < 0)
        {
            if (Preferences.Count < 500)
                Preferences.Add(new(Guid.NewGuid(), kind, input, value, scope, weight, teach));
        }
        else
        {
            var p = Preferences[index];
            Preferences[index] = p with { Count = Math.Min(p.Count + weight, 100), Pinned = p.Pinned || teach };
        }
    }

    public void ObserveSpeech(string raw, string app)
    {
        if (Learning != Level.High) return;
        foreach (string term in Regex.Matches(raw, @"\b[A-Z]{2,10}\b|\b[A-Za-z][a-z0-9]+(?:[A-Z][a-z0-9]+)+\b")
            .Select(m => m.Value).Distinct().Take(12))
            Observe(Kind.Vocabulary, "", term, app);
        foreach (string phrase in Regex.Matches(raw, @"\b[A-Z][a-z]+ [A-Z][a-z]+\b")
            .Select(m => m.Value).Distinct().Take(5))
            Observe(Kind.Vocabulary, "", phrase, app);
    }

    public void ObserveCorrection(string original, string edited, string app)
    {
        var before = original.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var after = edited.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int first = 0;
        while (first < Math.Min(before.Length, after.Length) && before[first] == after[first]) first++;
        int end = 0;
        while (end < Math.Min(before.Length, after.Length) - first && before[^(end + 1)] == after[^(end + 1)]) end++;
        int removed = before.Length - first - end, added = after.Length - first - end;
        if (removed is > 0 and <= 4 && added is > 0 and <= 4)
            Observe(Kind.Replacement, string.Join(" ", before.Skip(first).Take(removed)),
                string.Join(" ", after.Skip(first).Take(added)), app);
    }
}

sealed class StateStore(string path)
{
    internal string PathToState => path;

    public static StateStore ForUser()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.Create);
        if (!Path.IsPathFullyQualified(local))
            throw new InvalidOperationException("Windows did not resolve an absolute Local AppData directory.");
        return new(Path.Combine(local, "High Templar", "state.dat"));
    }

    public State Load()
    {
        byte[] encrypted;
        try { encrypted = File.ReadAllBytes(path); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            var initial = new State();
            Save(initial);
            return initial;
        }
        catch (Exception error) { throw new StateAccessException("Read encrypted settings", path, error); }

        byte[] json = Step("Decrypt settings for the current Windows user", path, () => Protect(encrypted, false));
        try
        {
            return Step("Read settings format", path, () => JsonSerializer.Deserialize<State>(json) ?? throw new InvalidDataException());
        }
        finally { Array.Clear(json); }
    }

    public void Save(State state)
    {
        string directory = Path.GetDirectoryName(path)!;
        Step("Create the local settings directory", directory, () => Directory.CreateDirectory(directory));
        byte[] bytes = Step("Encrypt settings for the current Windows user", path,
            () => Protect(JsonSerializer.SerializeToUtf8Bytes(state), true));
        string temp = path + ".tmp";
        Step("Write encrypted settings", temp, () => { File.WriteAllBytes(temp, bytes); return true; });
        Step("Replace the settings file", path, () => { File.Move(temp, path, true); return true; });
    }

    static T Step<T>(string operation, string target, Func<T> run)
    {
        try { return run(); }
        catch (Exception error) { throw new StateAccessException(operation, target, error); }
    }

    static byte[] Protect(byte[] data, bool encrypt)
    {
        var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var input = new Blob { Size = data.Length, Data = pin.AddrOfPinnedObject() };
            bool ok = encrypt
                ? CryptProtectData(ref input, null, 0, 0, 0, 1, out var output)
                : CryptUnprotectData(ref input, 0, 0, 0, 0, 1, out output);
            if (!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                byte[] result = new byte[output.Size];
                Marshal.Copy(output.Data, result, 0, result.Length);
                return result;
            }
            finally { LocalFree(output.Data); }
        }
        finally { Array.Clear(data); pin.Free(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Blob { public int Size; public nint Data; }
    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CryptProtectData(ref Blob input, string? description, nint entropy, nint reserved, nint prompt, uint flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError = true)]
    static extern bool CryptUnprotectData(ref Blob input, nint description, nint entropy, nint reserved, nint prompt, uint flags, out Blob output);
    [DllImport("kernel32.dll")] static extern nint LocalFree(nint memory);
}

sealed class StateAccessException(string operation, string path, Exception cause)
    : Exception($"{operation}.\nPath: {path}\n{StartupFailure.Code(cause)}", cause)
{
}

static class StartupFailure
{
    public static string Code(Exception cause) =>
        cause is System.ComponentModel.Win32Exception native
            ? $"{cause.GetType().Name} (Windows error {native.NativeErrorCode})"
            : $"{cause.GetType().Name} (0x{cause.HResult:X8})";
}
