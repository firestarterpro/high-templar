using HighTemplar.Engine;

namespace HighTemplar.Application;

public sealed record ModeInfo(DictationMode Mode, string Name, ModeTier Tier, int Slot, string[] Prefixes, bool UsesClipboard, bool IsCurrent);

/// <summary>Use cases for recording and modes. Hotkeys, the palette and Logi Cool J all call these, never the coordinator directly.</summary>
public sealed class DictationService(DictationCoordinator coordinator, ISettingsSource settings, ISettingsWriter writer)
{
    public DictationState State => coordinator.Machine.State;
    /// <summary>A session exists (arming, listening or processing), whatever the state machine currently shows.</summary>
    public bool IsActive => coordinator.IsActive;
    /// <summary>The style of the running session (tap, hold or hands-free), or null when none is running.</summary>
    public RecordingStyle? ActiveStyle => coordinator.ActiveStyle;
    /// <summary>The take being processed right now (transcribing, rewriting or inserting), or null between takes and once a take has finished. Lets a control surface tell the take being rewritten from an older one.</summary>
    public Guid? CurrentTakeId => coordinator.CurrentTakeId;

    /// <summary>Raised on every dictation state change, on whatever thread caused it. Views marshal to their own thread.</summary>
    public event Action<StateChange> StateChanged { add => coordinator.Machine.Changed += value; remove => coordinator.Machine.Changed -= value; }

    /// <summary>Raised when a take finishes (pasted, held, copied or failed), on a background thread.</summary>
    public event Action<TakeResult> TakeCompleted { add => coordinator.TakeCompleted += value; remove => coordinator.TakeCompleted -= value; }
    public event Action<SessionResult> SessionEnded { add => coordinator.SessionEnded += value; remove => coordinator.SessionEnded -= value; }

    /// <summary>Tap: starts when idle, stops when a tap/hands-free session runs.</summary>
    public async Task<Result<Guid>> ToggleAsync(Guid? logiCommandId = null, CancellationToken ct = default)
    {
        if (coordinator.IsActive)
        {
            if (coordinator.ActiveStyle == RecordingStyle.Hold) return Result<Guid>.Fail(ReasonCode.AlreadyRunning, "Release hold-to-talk to stop.");
            await coordinator.StopAsync();
            return Result<Guid>.Success(Guid.Empty);
        }
        return await StartAsync(logiCommandId, ct);
    }

    /// <summary>
    /// Starts a session in the configured style and never stops one: when a session is already running (including one that appeared just
    /// after the caller looked) the answer is <see cref="ReasonCode.AlreadyRunning"/>. A surface that asked to start must not end up stopping.
    /// </summary>
    public Task<Result<Guid>> StartAsync(Guid? logiCommandId = null, CancellationToken ct = default) =>
        coordinator.StartAsync(settings.Current.Style == RecordingStyle.HandsFree ? RecordingStyle.HandsFree : RecordingStyle.Tap, logiCommandId, ct);

    public Task<Result<Guid>> HoldStartAsync(Guid? logiCommandId = null, CancellationToken ct = default) =>
        coordinator.StartAsync(RecordingStyle.Hold, logiCommandId, ct);

    public async Task HoldStopAsync()
    {
        if (coordinator.ActiveStyle == RecordingStyle.Hold) await coordinator.StopAsync();
    }

    public Task<Result<Guid>> StartHandsFreeAsync(Guid? logiCommandId = null, CancellationToken ct = default) =>
        coordinator.StartAsync(RecordingStyle.HandsFree, logiCommandId, ct);

    public Task<SessionResult?> StopAsync() => coordinator.StopAsync();
    public Task<SessionResult?> CancelAsync() => coordinator.CancelAsync();

    public IReadOnlyList<ModeInfo> ListModes() =>
        ModeCatalog.Visible.Select(m => new ModeInfo(m.Mode, m.Name, m.Tier, m.Slot, m.Prefixes, m.UsesClipboard,
            m.Mode == ModeCatalog.Canonical(settings.Current.Mode))).ToList();

    public void SelectMode(DictationMode mode) => writer.SetMode(mode);
}
