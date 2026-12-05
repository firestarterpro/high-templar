using HighTemplar.Application;
using HighTemplar.Engine;

namespace HighTemplar.Presentation;

// Everything the control surfaces need, behind small interfaces. The WinUI project and the Windows project supply the platform parts;
// the Application use cases are wrapped by the adapters below. View models depend only on these interfaces so they test without a UI.

/// <summary>Marshals work onto the UI thread. Tests use <see cref="ImmediateUiThread"/>.</summary>
public interface IUiThread { void Post(Action action); }

public sealed class ImmediateUiThread : IUiThread { public void Post(Action action) => action(); }

/// <summary>Recording and mode use cases plus the state stream. Adapter: <see cref="DictationActions"/>.</summary>
public interface IDictationActions
{
    DictationState State { get; }
    RecordingStyle? ActiveStyle { get; }
    event Action<DictationState>? StateChanged;
    event Action<TakeResult>? TakeCompleted;
    Task<Result<Guid>> ToggleAsync();
    Task HoldStartAsync();
    Task HoldStopAsync();
    Task CancelAsync();
    IReadOnlyList<ModeInfo> ListModes();
    void SelectMode(DictationMode mode);
}

public sealed class DictationActions : IDictationActions
{
    readonly DictationService service;
    readonly DictationCoordinator coordinator;

    public DictationActions(DictationService service, DictationCoordinator coordinator)
    {
        this.service = service;
        this.coordinator = coordinator;
        coordinator.Machine.Changed += c => StateChanged?.Invoke(c.To);
        coordinator.TakeCompleted += t => TakeCompleted?.Invoke(t);
    }

    public DictationState State => service.State;
    public RecordingStyle? ActiveStyle => coordinator.ActiveStyle;
    public event Action<DictationState>? StateChanged;
    public event Action<TakeResult>? TakeCompleted;
    public Task<Result<Guid>> ToggleAsync() => service.ToggleAsync();
    public async Task HoldStartAsync() => await service.HoldStartAsync();
    public Task HoldStopAsync() => service.HoldStopAsync();
    public async Task CancelAsync() => await service.CancelAsync();
    public IReadOnlyList<ModeInfo> ListModes() => service.ListModes();
    public void SelectMode(DictationMode mode) => service.SelectMode(mode);
}

/// <summary>Per-transcript actions. Adapter: <see cref="TranscriptActions"/>.</summary>
public interface ITranscriptActions
{
    Task<Result<Transcript>> RetransformAsync(Guid id, DictationMode? mode = null);
    Task<Result<Transcript>> AssignModeAsync(Guid id, DictationMode mode);
    Task<Result<InsertionResult>> CopyAsync(Guid id, bool raw = false);
    Task<Result<InsertionResult>> InsertAsync(Guid id, bool raw = false);
    Task SelectSlotAsync(int slot);
}

public sealed class TranscriptActions(TranscriptUseCases use) : ITranscriptActions
{
    public Task<Result<Transcript>> RetransformAsync(Guid id, DictationMode? mode = null) => use.RetransformAsync(id, mode);
    public Task<Result<Transcript>> AssignModeAsync(Guid id, DictationMode mode) => use.AssignModeAsync(id, mode);
    public Task<Result<InsertionResult>> CopyAsync(Guid id, bool raw = false) => use.CopyAsync(id, raw);
    public Task<Result<InsertionResult>> InsertAsync(Guid id, bool raw = false) => use.InsertAsync(id, raw);
    public async Task SelectSlotAsync(int slot) => await use.SelectSlotAsync(slot);
}

/// <summary>Read side of the transcript store: the last three, and the retained history.</summary>
public interface ITranscriptReader
{
    Task<IReadOnlyList<Transcript>> RecentAsync(int count);
    Task<Transcript?> GetAsync(Guid id);
}

public sealed class StoreTranscriptReader(ITranscriptStore store) : ITranscriptReader
{
    public Task<IReadOnlyList<Transcript>> RecentAsync(int count) => store.RecentAsync(count, CancellationToken.None);
    public Task<Transcript?> GetAsync(Guid id) => store.GetAsync(id, CancellationToken.None);
}

/// <summary>Current foreground destination as evidence, from <see cref="ITargetService"/> (the UI never tracks targets itself).</summary>
public interface ITargetProbe { Task<TargetInfo> CurrentAsync(); }

public sealed class TargetProbe(ITargetService targets) : ITargetProbe
{
    public Task<TargetInfo> CurrentAsync() => targets.CaptureAsync(CancellationToken.None);
}

// ---- Platform seams. Phase 4 (HighTemplar.Windows) implements these; Phase 5 ships dev fakes. -----------------------------------

/// <summary>Applies the non-activating, tool-window, click-through-free style to the HUD window.</summary>
public interface IHudWindowStyler { void Apply(IntPtr hwnd); }

public interface ISingleInstance
{
    /// <summary>True when this process is the first instance. A second launch must return false and signal <see cref="RevealRequested"/> in the first.</summary>
    bool TryAcquire();
    event Action? RevealRequested;
}

public sealed record HotkeyRegistration(bool Ok, string Message);

public interface IHotkeyService
{
    /// <summary>Register the chord, replacing the previous one. Never throws for a conflict; returns the reason.</summary>
    HotkeyRegistration Register(string chord);
    /// <summary>Tap or hands-free toggle chord pressed.</summary>
    event Action? TogglePressed;
    /// <summary>Hold-to-talk chord went down / up.</summary>
    event Action? HoldStarted;
    event Action? HoldEnded;
    /// <summary>Palette chord pressed.</summary>
    event Action? PalettePressed;
}

public interface ILogsLocator
{
    string LogsFolder { get; }
    void Open();
}

/// <summary>Microphones the capture layer can open.</summary>
public interface IMicrophoneCatalog { IReadOnlyList<string> Devices(); }

/// <summary>Returns keyboard focus to the destination that was foreground before the palette opened.</summary>
public interface IDestinationFocus { Task ReturnAsync(); }

/// <summary>Palette window control, implemented by the WinUI project.</summary>
public interface IPaletteHost
{
    void Hide();
}

/// <summary>Opens the Command Center, optionally on a page. Implemented by the WinUI project.</summary>
public interface ICommandCenterHost
{
    void Show(CommandCenterPage? page = null);
}

// ---- Settings seam: view models never touch the protected store directly. -------------------------------------------------------

public sealed record UiSettings
{
    public bool UseOffline { get; init; }
    public string InputDevice { get; init; } = "";
    public string Shortcut { get; init; } = "F9";
    public RecordingStyle Style { get; init; } = RecordingStyle.Tap;
    public InsertPreference InsertPreference { get; init; } = InsertPreference.InsertRawOnTransformFailure;
    public ClipboardPolicy ClipboardPolicy { get; init; } = ClipboardPolicy.KeepDictatedText;
    public bool HasApiKey { get; init; }
}

public interface IUiSettingsStore
{
    UiSettings Load();
    /// <summary>Persist. <paramref name="newApiKey"/> null leaves the key alone; empty removes it. The key is never read back out.</summary>
    void Save(UiSettings settings, string? newApiKey);
}

// ---- Diagnostics read side -----------------------------------------------------------------------------------------------------

public interface IDiagnosticsReader { IReadOnlyList<DiagnosticEvent> Recent(int count); }

// ---- Deep links ----------------------------------------------------------------------------------------------------------------

public enum CommandCenterPage { Session, Recent, History, Settings, Diagnostics }

/// <summary>Public deep-link API for Logi Cool J and other surfaces.</summary>
public interface IDeepLinks
{
    void ShowTranscript(Guid id);
    void ShowDiagnostics();
}

public sealed record DeepLink(CommandCenterPage Page, Guid? TranscriptId = null);

public sealed class DeepLinkRouter : IDeepLinks
{
    public event Action<DeepLink>? Requested;
    public void ShowTranscript(Guid id) => Requested?.Invoke(new(CommandCenterPage.History, id));
    public void ShowDiagnostics() => Requested?.Invoke(new(CommandCenterPage.Diagnostics));
}
