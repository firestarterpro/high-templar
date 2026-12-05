namespace HighTemplar.Windows;

/// <summary>What UI Automation says about the focused element. <see cref="Known"/> is false when UIA could not answer.</summary>
public sealed record UiaEvidence(bool Known, bool IsPassword, bool SupportsValueWrite, string ControlType);

public interface IUiaProbe { UiaEvidence ReadFocused(); }

public enum UiaInsertOutcome { Confirmed, NotApplicable, Failed }

/// <summary>
/// Writes text into the focused element through UI Automation. Only the one case that is safe and provable is allowed: a writable
/// ValuePattern that is currently EMPTY and not a password field, with the value read back afterwards. Anything else returns
/// NotApplicable so the caller falls back to paste. A non-empty field is never overwritten.
/// </summary>
public interface IUiaInserter { UiaInsertOutcome TryInsertIntoEmptyField(string text); }
