using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;

using HighTemplar.Windows;

namespace HighTemplar.Windows.Uia;

/// <summary>
/// Reads the focused element through UI Automation (IsPassword, ValuePattern). Covers browsers, UWP and WinUI fields that the
/// Win32 style check cannot see. Any failure returns Known=false, which callers must treat as "no evidence", not "safe".
/// </summary>
public sealed class FlaUiaProbe : IUiaProbe, IUiaInserter, IDisposable
{
    readonly UIA3Automation automation = new();

    public UiaEvidence ReadFocused()
    {
        try
        {
            AutomationElement? el = automation.FocusedElement();
            if (el is null) return new(false, false, false, "");
            bool password = el.Properties.IsPassword.ValueOrDefault;
            bool writable = el.Patterns.Value.IsSupported && !el.Patterns.Value.Pattern.IsReadOnly.ValueOrDefault;
            return new(true, password, writable, el.Properties.ControlType.ValueOrDefault.ToString());
        }
        catch { return new(false, false, false, ""); }
    }

    public UiaInsertOutcome TryInsertIntoEmptyField(string text)
    {
        try
        {
            AutomationElement? el = automation.FocusedElement();
            if (el is null || el.Properties.IsPassword.ValueOrDefault) return UiaInsertOutcome.NotApplicable;
            if (!el.Patterns.Value.IsSupported) return UiaInsertOutcome.NotApplicable;
            var pattern = el.Patterns.Value.Pattern;
            if (pattern.IsReadOnly.ValueOrDefault) return UiaInsertOutcome.NotApplicable;
            if (!string.IsNullOrEmpty(pattern.Value.ValueOrDefault)) return UiaInsertOutcome.NotApplicable; // never overwrite existing text
            pattern.SetValue(text);
            return pattern.Value.ValueOrDefault == text ? UiaInsertOutcome.Confirmed : UiaInsertOutcome.Failed;
        }
        catch { return UiaInsertOutcome.Failed; }
    }

    public void Dispose() => automation.Dispose();
}
