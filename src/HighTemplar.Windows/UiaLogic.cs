namespace HighTemplar.Windows;

/// <summary>The few facts about the focused UI Automation element the probe logic needs (an adapter over FlaUI keeps the library out of this assembly).</summary>
public interface IUiaFocusedElement
{
    /// <summary>False when the IsPassword property is not supported or could not be read: absence is not an answer.</summary>
    bool TryGetIsPassword(out bool isPassword);
    string ControlType { get; }
    bool ValuePatternSupported { get; }
    bool TryGetReadOnly(out bool readOnly);
    /// <summary>
    /// Current value; null or empty when the field is empty. MUST throw when the value cannot be read (property unsupported, provider
    /// failure): an unreadable value is "unknown", never "empty", because the caller refuses to overwrite existing text.
    /// </summary>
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
    /// For adapters over a library whose "value or default" accessor hides failures: <paramref name="readable"/> false means the
    /// property could not be read, which is unknown and must surface as an exception (see <see cref="IUiaFocusedElement.ReadValue"/>).
    /// A readable null is an empty field.
    /// </summary>
    public static string? ValueOrThrow(bool readable, string? value) =>
        readable ? value : throw new InvalidOperationException("The UI Automation value could not be read.");

    /// <summary>
    /// Empty-field value write. <paramref name="targetStillForeground"/> is asked right before the write (a field that belongs to
    /// another window by now is never written; a throwing check counts as a failure before any write). <paramref name="tryBeginWrite"/>
    /// is the atomic hand-over with the caller (see <see cref="UiaWriteGate"/>): false means the caller already gave up, so nothing
    /// is written; true means the write is issued and a timeout from now on is ambiguous.
    /// </summary>
    public static UiaInsertOutcome Insert(IUiaFocusedElement? el, string text, Func<bool> targetStillForeground, Func<bool> tryBeginWrite)
    {
        if (el is null) return UiaInsertOutcome.NotApplicable;
        try
        {
            if (!el.TryGetIsPassword(out bool password) || password) return UiaInsertOutcome.NotApplicable; // unknown is treated like protected
            if (!el.ValuePatternSupported) return UiaInsertOutcome.NotApplicable;
            if (!el.TryGetReadOnly(out bool readOnly) || readOnly) return UiaInsertOutcome.NotApplicable;
            if (!string.IsNullOrEmpty(el.ReadValue())) return UiaInsertOutcome.NotApplicable; // never overwrite existing text; an unreadable value throws
            if (!targetStillForeground()) return UiaInsertOutcome.NotApplicable; // focus moved to another window while we were reading
        }
        catch (Exception) { return UiaInsertOutcome.Failed; } // nothing was written
        if (!tryBeginWrite()) return UiaInsertOutcome.NotApplicable;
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
