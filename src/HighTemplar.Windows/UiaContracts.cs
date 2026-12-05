namespace HighTemplar.Windows;

/// <summary>What UI Automation says about the focused element. <see cref="Known"/> is false when UIA could not answer.</summary>
public sealed record UiaEvidence(bool Known, bool IsPassword, bool SupportsValueWrite, string ControlType);

public interface IUiaProbe { UiaEvidence ReadFocused(); }

/// <summary>
/// Optional non-blocking form of <see cref="IUiaProbe"/>. A probe that implements it never blocks the caller and honours cancellation;
/// <see cref="WinTargetService"/> prefers it over wrapping the synchronous call in a pool task.
/// </summary>
public interface IUiaProbeAsync { Task<UiaEvidence> ReadFocusedAsync(CancellationToken ct); }

/// <summary>
/// Confirmed: written and read back. NotApplicable: nothing was written (the caller may paste). Failed: the write did not happen
/// (the caller may paste). WrittenUnverified: the text may be in the field (the write was issued but the read-back differed, threw
/// or never came back), so the caller must NOT paste it a second time.
/// </summary>
public enum UiaInsertOutcome { Confirmed, NotApplicable, Failed, WrittenUnverified }

/// <summary>
/// Writes text into the focused element through UI Automation. Only the one case that is safe and provable is allowed: a writable
/// ValuePattern that is currently EMPTY and not a password field, with the value read back afterwards. Anything else returns
/// NotApplicable so the caller falls back to paste. A non-empty field is never overwritten.
/// </summary>
public interface IUiaInserter { UiaInsertOutcome TryInsertIntoEmptyField(string text); }

/// <summary>Optional non-blocking form of <see cref="IUiaInserter"/>, bounded by the implementation.</summary>
public interface IUiaInserterAsync { Task<UiaInsertOutcome> TryInsertIntoEmptyFieldAsync(string text, CancellationToken ct); }
