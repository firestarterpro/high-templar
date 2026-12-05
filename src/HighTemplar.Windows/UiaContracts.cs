namespace HighTemplar.Windows;

/// <summary>What UI Automation says about the focused element. <see cref="Known"/> is false when UIA could not answer.</summary>
public sealed record UiaEvidence(bool Known, bool IsPassword, bool SupportsValueWrite, string ControlType);

public interface IUiaProbe { UiaEvidence ReadFocused(); }
