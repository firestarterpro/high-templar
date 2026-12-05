using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;

using HighTemplar.Windows;

namespace HighTemplar.Windows.Uia;

/// <summary>
/// Reads the focused element through UI Automation (IsPassword, ValuePattern). Covers browsers, UWP and WinUI fields that the
/// Win32 style check cannot see. Any failure returns Known=false, which callers must treat as "no evidence", not "safe".
/// All UIA calls run on one dedicated MTA worker thread (see <see cref="UiaThreadWorker{TSession}"/>): the automation object is
/// created lazily there, never on the thread that constructed the probe. A call that hangs fails closed and flags the worker, so
/// later calls fail immediately instead of queuing behind it.
/// </summary>
public sealed class FlaUiaProbe : IUiaProbe, IUiaProbeAsync, IUiaInserter, IUiaInserterAsync, IDisposable
{
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromMilliseconds(1500);
    public static readonly TimeSpan InsertTimeout = TimeSpan.FromSeconds(2);

    readonly UiaThreadWorker<UIA3Automation> worker = new(CreateAutomation, "HighTemplar.Uia");

    static UIA3Automation CreateAutomation()
    {
        var automation = new UIA3Automation();
        // Defence in depth: UIA's own default is about 20 s.
        automation.TransactionTimeout = TimeSpan.FromSeconds(3);
        automation.ConnectionTimeout = TimeSpan.FromSeconds(3);
        return automation;
    }

    /// <summary>True while an earlier UIA call is stuck inside a provider.</summary>
    public bool Wedged => worker.Wedged;

    public async Task<UiaEvidence> ReadFocusedAsync(CancellationToken ct)
    {
        var r = await worker.RunAsync(a =>
        {
            AutomationElement? el = a.FocusedElement();
            return el is null ? UiaLogic.Unknown : UiaLogic.Read(new FlaElement(el));
        }, ReadTimeout, ct).ConfigureAwait(false);
        return r.Status == UiaCallStatus.Completed && r.Value is not null ? r.Value : UiaLogic.Unknown;
    }

    public UiaEvidence ReadFocused() => ReadFocusedAsync(CancellationToken.None).GetAwaiter().GetResult();

    public async Task<UiaInsertOutcome> TryInsertIntoEmptyFieldAsync(string text, CancellationToken ct)
    {
        var abandoned = false;
        var writeStarted = false;
        var r = await worker.RunAsync(a =>
        {
            AutomationElement? el = a.FocusedElement();
            return UiaLogic.Insert(el is null ? null : new FlaElement(el), text, () => Volatile.Read(ref abandoned), () => Volatile.Write(ref writeStarted, true));
        }, InsertTimeout, ct).ConfigureAwait(false);

        switch (r.Status)
        {
            case UiaCallStatus.Completed: return r.Value;
            case UiaCallStatus.TimedOut:
                Volatile.Write(ref abandoned, true); // if the worker has not reached the write yet, it never will
                // Once the write was issued the field may hold the text, so the caller must not paste it again.
                return Volatile.Read(ref writeStarted) ? UiaInsertOutcome.WrittenUnverified : UiaInsertOutcome.Failed;
            default: return UiaInsertOutcome.Failed; // wedged, faulted before the write, or disposed: nothing was written
        }
    }

    public UiaInsertOutcome TryInsertIntoEmptyField(string text) => TryInsertIntoEmptyFieldAsync(text, CancellationToken.None).GetAwaiter().GetResult();

    public void Dispose() => worker.Dispose();

    sealed class FlaElement(AutomationElement el) : IUiaFocusedElement
    {
        public bool TryGetIsPassword(out bool isPassword) => el.Properties.IsPassword.TryGetValue(out isPassword);
        public string ControlType => el.Properties.ControlType.ValueOrDefault.ToString();
        public bool ValuePatternSupported => el.Patterns.Value.IsSupported;
        public bool TryGetReadOnly(out bool readOnly) => el.Patterns.Value.Pattern.IsReadOnly.TryGetValue(out readOnly);
        public string? ReadValue() => el.Patterns.Value.Pattern.Value.ValueOrDefault;
        public void SetValue(string text) => el.Patterns.Value.Pattern.SetValue(text);
    }
}
