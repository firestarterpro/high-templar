namespace HighTemplar.Engine;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
    Task Delay(TimeSpan delay, CancellationToken ct);
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    public Task Delay(TimeSpan delay, CancellationToken ct) => Task.Delay(delay, ct);
}

/// <summary>Mono 16-bit PCM frame, normally 100 ms.</summary>
public sealed record AudioFrame(short[] Samples, int SampleRate)
{
    public int DurationMs => (int)((long)Samples.Length * 1000 / SampleRate);
    public double Rms()
    {
        if (Samples.Length == 0) return 0;
        double energy = 0;
        foreach (short s in Samples) energy += (double)s * s;
        return Math.Sqrt(energy / Samples.Length);
    }
}

public interface IAudioCapture : IAsyncDisposable
{
    int SampleRate { get; }
    /// <summary>Live frames until cancelled or the device fails (throw <see cref="AudioException"/>).</summary>
    IAsyncEnumerable<AudioFrame> FramesAsync(CancellationToken ct);
}

public interface IAudioSource
{
    /// <summary>One capture device for the whole session. Phase 4 implements this with WASAPI or WinMM.</summary>
    Task<IAudioCapture> OpenAsync(string inputDevice, CancellationToken ct);
}

public sealed class AudioException(ReasonCode reason, string message, Exception? inner = null) : Exception(message, inner)
{
    public ReasonCode Reason { get; } = reason;
}

public sealed record TranscriptionRequest(byte[] Wav, IReadOnlyList<string> VocabularyHints);

public interface ITranscriptionProvider
{
    ProviderId Id { get; }
    /// <summary>Returns the transcript text. Throw <see cref="ProviderException"/> for classified failures.</summary>
    Task<string> TranscribeAsync(TranscriptionRequest request, CancellationToken ct);
}

public interface ITransformProvider
{
    ProviderId Id { get; }
    Task<string> TransformAsync(string raw, DictationMode mode, IReadOnlyList<string> hints, ContextPack? context, CancellationToken ct);
}

public interface ITranscriptStore
{
    Task SaveAsync(Transcript transcript, CancellationToken ct);
    Task<Transcript?> GetAsync(Guid id, CancellationToken ct);
    /// <summary>Newest first.</summary>
    Task<IReadOnlyList<Transcript>> RecentAsync(int count, CancellationToken ct);
}

public sealed record DictationSettings
{
    public RecordingStyle Style { get; init; } = RecordingStyle.Tap;
    public bool SilenceStop { get; init; } = true;
    public int PauseMs { get; init; } = 1600;
    public int HardEndMs { get; init; } = 45000;
    public int IdleStopMs { get; init; } = 60000;
    public int Sensitivity { get; init; } = 88;
    public string InputDevice { get; init; } = "";
    public DictationMode Mode { get; init; } = DictationMode.Clean;
    public bool AutoMode { get; init; } = true;
    public InsertPreference InsertPreference { get; init; } = InsertPreference.InsertRawOnTransformFailure;
    public ClipboardPolicy ClipboardPolicy { get; init; } = ClipboardPolicy.KeepDictatedText;
    public IReadOnlyList<string> VocabularyHints { get; init; } = [];
    public UsageCaps Caps { get; init; } = new();
    public IReadOnlyList<StandingRule> StandingRules { get; init; } = [];
}

/// <summary>Phase 4 reads the text clipboard. Only called for modes that declare clipboard use.</summary>
public interface IClipboardReader { Task<string?> ReadTextAsync(CancellationToken ct); }

/// <summary>Local engine used when the cloud cannot be reached or is rate limited.</summary>
public interface IOfflineTranscriber : ITranscriptionProvider { bool IsAvailable { get; } }

public interface ISettingsSource { DictationSettings Current { get; } }

public sealed class StaticSettings(DictationSettings settings) : ISettingsSource
{
    public DictationSettings Current { get; set; } = settings;
}

/// <summary>Picks the mode for a raw transcript. Phase 5 may swap in a preference-aware resolver.</summary>
public interface IModeResolver { DictationMode Resolve(string raw, string targetApp, DictationSettings settings); }

public sealed class DefaultModeResolver(PreferenceBook? book = null) : IModeResolver
{
    public DictationMode Resolve(string raw, string targetApp, DictationSettings s) =>
        ModeCatalog.Canonical(ModeSelector.Select(raw, s.Mode, s.AutoMode, book, targetApp));
}

/// <summary>Provider choice and credentials. Implemented by the protected settings store; values are never logged.</summary>
public interface IProviderSettings
{
    string GroqApiKey { get; }
    bool UseOffline { get; }
}

public interface ISettingsWriter { void SetMode(DictationMode mode); }
