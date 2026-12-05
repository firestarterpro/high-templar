using HighTemplar.Engine;

namespace HighTemplar.ViewModels;

/// <summary>The settings the Settings page may edit. The adapter over the protected settings store lives next to the host.</summary>
public sealed record EditableSettings(UsageCaps Caps, RecordingStyle Style, ClipboardPolicy ClipboardPolicy, bool UseOffline, bool Sounds, bool AutoMode, string Shortcut = "F9", int PauseMs = 1600, bool SilenceStop = true);

public interface ISettingsEditor
{
    EditableSettings Load();
    void Save(EditableSettings settings);
}

/// <summary>
/// Settings page logic. Cap fields are validated and refused when out of range instead of being silently clamped, so the cap meter
/// never shows a limit the owner did not type. The API key is deliberately not here: provider credentials are entered through
/// the protected credential flow and never appear in a view model.
/// </summary>
public sealed class SettingsViewModel(ISettingsEditor editor, Func<string, bool>? shortcutValid = null) : ObservableBase
{
    public static readonly (int Min, int Max) TextTokens = (1_000, 10_000_000), TextRequests = (10, 100_000),
        AudioSeconds = (60, 86_400), ClipboardTokens = (100, 20_000);
    public static readonly (int Min, int Max) WarnPercentRange = (50, 95);
    /// <summary>How long a silence must last before a take ends and is pasted (Tap with auto-stop, and hands-free).</summary>
    public static readonly (int Min, int Max) PauseMsRange = (800, 10_000);

    int tokens, requests, audio, clipboard, warnPercent;
    RecordingStyle style;
    ClipboardPolicy policy;
    bool offline, sounds, autoMode, silenceStop = true;
    int pauseMs = 1600;
    string message = "", shortcut = "F9";
    IReadOnlyList<string> errors = [];

    public int TextTokensPerDay { get => tokens; set => Set(ref tokens, value); }
    public int TextRequestsPerDay { get => requests; set => Set(ref requests, value); }
    public int AudioSecondsPerDay { get => audio; set => Set(ref audio, value); }
    public int ClipboardTokenCap { get => clipboard; set => Set(ref clipboard, value); }
    public int WarnPercent { get => warnPercent; set => Set(ref warnPercent, value); }
    public RecordingStyle Style { get => style; set => Set(ref style, value); }
    public ClipboardPolicy ClipboardPolicy { get => policy; set => Set(ref policy, value); }
    public int PauseMs { get => pauseMs; set => Set(ref pauseMs, value); }
    public bool SilenceStop { get => silenceStop; set => Set(ref silenceStop, value); }
    public bool UseOffline { get => offline; set => Set(ref offline, value); }
    public bool Sounds { get => sounds; set => Set(ref sounds, value); }
    public bool AutoMode { get => autoMode; set => Set(ref autoMode, value); }
    /// <summary>Hold-to-talk key, such as F9 or Pause. Validated by the host's key parser so a typo can never leave the key unbound.</summary>
    public string Shortcut { get => shortcut; set => Set(ref shortcut, value); }
    /// <summary>Raised after a successful save so the host can rebind the hold key.</summary>
    public event Action? Saved;
    public string Message { get => message; private set => Set(ref message, value); }
    public IReadOnlyList<string> Errors { get => errors; private set => Set(ref errors, value); }

    public void Load()
    {
        var s = editor.Load();
        TextTokensPerDay = s.Caps.TextTokensPerDay;
        TextRequestsPerDay = s.Caps.TextRequestsPerDay;
        AudioSecondsPerDay = s.Caps.AudioSecondsPerDay;
        ClipboardTokenCap = s.Caps.ClipboardTokenCap;
        WarnPercent = (int)Math.Round(s.Caps.WarnFraction * 100);
        Style = s.Style; ClipboardPolicy = s.ClipboardPolicy; UseOffline = s.UseOffline; Sounds = s.Sounds; AutoMode = s.AutoMode; Shortcut = s.Shortcut;
        PauseMs = s.PauseMs; SilenceStop = s.SilenceStop;
        Errors = []; Message = "";
    }

    public IReadOnlyList<string> Validate()
    {
        var list = new List<string>();
        void Check(string name, int v, (int Min, int Max) r) { if (v < r.Min || v > r.Max) list.Add($"{name} must be between {r.Min:N0} and {r.Max:N0}."); }
        Check("Rewrite tokens per day", TextTokensPerDay, TextTokens);
        Check("Rewrite requests per day", TextRequestsPerDay, TextRequests);
        Check("Audio seconds per day", AudioSecondsPerDay, AudioSeconds);
        Check("Clipboard excerpt tokens", ClipboardTokenCap, ClipboardTokens);
        Check("Warning percent", WarnPercent, WarnPercentRange);
        Check("Pause before a take ends (ms)", PauseMs, PauseMsRange);
        if (shortcutValid is not null && !shortcutValid(Shortcut)) list.Add($"'{Shortcut}' is not a key I can use. Pick a key that types nothing: F1 to F24, Pause, ScrollLock, Insert, Home, End, PageUp or PageDown. Letters, digits and Space are not allowed because they would start a recording while you type.");
        return list;
    }

    /// <summary>Saves only when every field is valid. Returns whether it saved.</summary>
    public bool Save()
    {
        Errors = Validate();
        if (Errors.Count > 0) { Message = "Not saved: fix the highlighted values."; return false; }
        // Start from the saved caps so the provider-limit fields this page does not edit (per-minute, per-hour, speech per day) survive a save.
        var caps = editor.Load().Caps with
        {
            TextTokensPerDay = TextTokensPerDay, TextRequestsPerDay = TextRequestsPerDay, AudioSecondsPerDay = AudioSecondsPerDay,
            ClipboardTokenCap = ClipboardTokenCap, WarnFraction = WarnPercent / 100.0
        };
        editor.Save(new EditableSettings(caps, Style, ClipboardPolicy, UseOffline, Sounds, AutoMode, Shortcut.Trim(), PauseMs, SilenceStop));
        Message = "Saved.";
        Saved?.Invoke();
        return true;
    }

    public void ResetCapsToDefaults()
    {
        var d = new UsageCaps();
        TextTokensPerDay = d.TextTokensPerDay; TextRequestsPerDay = d.TextRequestsPerDay; AudioSecondsPerDay = d.AudioSecondsPerDay;
        ClipboardTokenCap = d.ClipboardTokenCap; WarnPercent = (int)Math.Round(d.WarnFraction * 100);
    }
}

/// <summary>Adapter over the DPAPI-protected settings store. Writes only the fields the Settings page owns.</summary>
public sealed class SettingsEditorAdapter(HighTemplar.Persistence.ProtectedSettingsStore store) : ISettingsEditor
{
    public EditableSettings Load()
    {
        var p = store.Persisted;
        return new(p.Caps, p.Style, p.ClipboardPolicy, p.UseOffline, p.Sounds, p.AutoMode, p.Shortcut, p.PauseMs, p.SilenceStop);
    }

    public void Save(EditableSettings s) => store.Update(p => p with
    {
        Caps = s.Caps, Style = s.Style, ClipboardPolicy = s.ClipboardPolicy, UseOffline = s.UseOffline, Sounds = s.Sounds, AutoMode = s.AutoMode, Shortcut = s.Shortcut, PauseMs = s.PauseMs, SilenceStop = s.SilenceStop
    });
}
