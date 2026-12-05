using HighTemplar.Engine;

namespace HighTemplar.Persistence;

/// <summary>Everything the user configures. Lives only inside the DPAPI-protected file; never written to diagnostics.</summary>
public sealed record PersistedSettings
{
    public int Version { get; init; } = 1;
    public RecordingStyle Style { get; init; } = RecordingStyle.Tap;
    public bool SilenceStop { get; init; } = true;
    public int PauseMs { get; init; } = 1600;
    public int HardEndMs { get; init; } = 45000;
    public int IdleStopMs { get; init; } = 60000;
    public int GuardMs { get; init; } = 1000;
    public int Sensitivity { get; init; } = 88;
    public string InputDevice { get; init; } = "";
    public DictationMode Mode { get; init; } = DictationMode.Clean;
    public bool AutoMode { get; init; } = true;
    public InsertPreference InsertPreference { get; init; } = InsertPreference.InsertRawOnTransformFailure;
    public ClipboardPolicy ClipboardPolicy { get; init; } = ClipboardPolicy.KeepDictatedText;
    /// <summary>Owner choice (main window toggle): also leave dictated text on the clipboard after inserting. Off by default: the previous clipboard text is put back.</summary>
    public bool CopyToClipboard { get; init; }
    /// <summary>Show the floating status pop-up near the top of the screen. Off by default: status lives in the main window.</summary>
    public bool ShowFloatingStatus { get; init; }
    public string Shortcut { get; init; } = "F9";
    public bool UseOffline { get; init; }
    public string GroqApiKey { get; init; } = "";
    public bool Sounds { get; init; } = true;
    public bool EmojiEnabled { get; init; }
    public LearningLevel Learning { get; init; } = LearningLevel.High;
    public List<Preference> Preferences { get; init; } = [];
    /// <summary>Adjustable caps shown by the in-app cap meter, including the clipboard excerpt limit.</summary>
    public UsageCaps Caps { get; init; } = new();
    public List<StandingRule> StandingRules { get; init; } = [];

    /// <summary>The policy the pipeline uses: copy-only stays copy-only; otherwise the toggle decides between keeping the dictated text and restoring the previous clipboard text.</summary>
    public ClipboardPolicy EffectiveClipboardPolicy =>
        ClipboardPolicy == ClipboardPolicy.CopyOnly ? ClipboardPolicy.CopyOnly
        : CopyToClipboard ? ClipboardPolicy.KeepDictatedText : ClipboardPolicy.PreservePreviousText;

    public DictationSettings ToDictationSettings() => new()
    {
        Style = Style, SilenceStop = SilenceStop, PauseMs = PauseMs, HardEndMs = HardEndMs, IdleStopMs = IdleStopMs,
        Sensitivity = Sensitivity, InputDevice = InputDevice, Mode = Mode, AutoMode = AutoMode,
        InsertPreference = InsertPreference, ClipboardPolicy = EffectiveClipboardPolicy, Caps = Caps, StandingRules = StandingRules,
        VocabularyHints = Preferences.Where(p => p.Kind == PreferenceKind.Vocabulary && p.Active).Select(p => p.Value).Distinct().Take(12).ToList()
    };
}

/// <summary>Protected settings file plus live <see cref="ISettingsSource"/>. Updates are atomic and serialized.</summary>
public sealed class ProtectedSettingsStore(ProtectedFile file) : ISettingsSource, IProviderSettings, ISettingsWriter
{
    readonly object gate = new();
    PersistedSettings? cached;

    public bool Exists => file.Exists;

    public PersistedSettings Persisted
    {
        get { lock (gate) return cached ??= file.Read<PersistedSettings>() ?? new(); }
    }

    DictationSettings ISettingsSource.Current => Persisted.ToDictationSettings();

    string IProviderSettings.GroqApiKey => Persisted.GroqApiKey;
    bool IProviderSettings.UseOffline => Persisted.UseOffline;
    void ISettingsWriter.SetMode(DictationMode mode) => Update(p => p with { Mode = mode });

    /// <summary>True when a provider key is stored. Never exposes the key itself.</summary>
    public bool HasGroqKey => !string.IsNullOrWhiteSpace(Persisted.GroqApiKey);

    /// <summary>Stores the key inside the DPAPI-protected settings file only. An empty value is refused so a blank box cannot erase a key.</summary>
    public bool SetGroqKey(string? key)
    {
        string trimmed = (key ?? "").Trim();
        if (trimmed.Length == 0) return false;
        Update(p => p with { GroqApiKey = trimmed });
        return true;
    }

    public PersistedSettings Update(Func<PersistedSettings, PersistedSettings> change)
    {
        lock (gate)
        {
            var next = change(cached ??= file.Read<PersistedSettings>() ?? new());
            file.Write(next);
            cached = next;
            return next;
        }
    }
}
