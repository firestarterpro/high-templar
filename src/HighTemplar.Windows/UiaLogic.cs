namespace HighTemplar.Windows;

/// <summary>The few facts about the focused UI Automation element the probe logic needs (an adapter over FlaUI keeps the library out of this assembly).</summary>
public interface IUiaFocusedElement
{
    /// <summary>False when the IsPassword property is not supported or could not be read: absence is not an answer.</summary>
    bool TryGetIsPassword(out bool isPassword);
    string ControlType { get; }
    bool ValuePatternSupported { get; }
    bool TryGetReadOnly(out bool readOnly);
    /// <summary>Current value; null when empty or not provided. Throws when the provider fails.</summary>
    string? ReadValue();
    void SetValue(string text);
}

/// <summary>Pure UIA decision logic, separated from FlaUI so the fail-closed rules can be unit tested.</summary>
public static class UiaLogic
{
    /// <summary>
    /// Known=true only when the element answered the password question. A missing IsPassword property is "no answer" (Known=false),
    /// never "not a password field", so ResolveProtection can mark the destination unverified.
    /// </summary>
    public static UiaEvidence Read(IUiaFocusedElement? el)
    {
        if (el is null) return Unknown;
        try
        {
            if (!el.TryGetIsPassword(out bool password)) return Unknown;
            bool writable = false;
            if (el.ValuePatternSupported && el.TryGetReadOnly(out bool ro)) writable = !ro;
            return new(true, password, writable, el.ControlType);
        }
        catch (Exception) { return Unknown; }
    }

    public static readonly UiaEvidence Unknown = new(false, false, false, "");

    /// <summary>
    /// Empty-field value write. <paramref name="abandoned"/> is checked right before the write so a request the caller already gave up
    /// on never lands late; <paramref name="onWriteStarted"/> tells the caller the outcome of a timeout is ambiguous from that point.
    /// </summary>
    public static UiaInsertOutcome Insert(IUiaFocusedElement? el, string text, Func<bool> abandoned, Action onWriteStarted)
    {
        if (el is null) return UiaInsertOutcome.NotApplicable;
        try
        {
            if (!el.TryGetIsPassword(out bool password) || password) return UiaInsertOutcome.NotApplicable; // unknown is treated like protected
            if (!el.ValuePatternSupported) return UiaInsertOutcome.NotApplicable;
            if (!el.TryGetReadOnly(out bool readOnly) || readOnly) return UiaInsertOutcome.NotApplicable;
            if (!string.IsNullOrEmpty(el.ReadValue())) return UiaInsertOutcome.NotApplicable; // never overwrite existing text
        }
        catch (Exception) { return UiaInsertOutcome.Failed; } // nothing was written
        if (abandoned()) return UiaInsertOutcome.NotApplicable;

        onWriteStarted();
        try { el.SetValue(text); }
        catch (Exception)
        {
            // The provider threw; it may or may not have applied the value. If the field is no longer empty, assume it was.
            try { return string.IsNullOrEmpty(el.ReadValue()) ? UiaInsertOutcome.Failed : UiaInsertOutcome.WrittenUnverified; }
            catch (Exception) { return UiaInsertOutcome.WrittenUnverified; }
        }
        try { return el.ReadValue() == text ? UiaInsertOutcome.Confirmed : UiaInsertOutcome.WrittenUnverified; }
        catch (Exception) { return UiaInsertOutcome.WrittenUnverified; }
    }
}
