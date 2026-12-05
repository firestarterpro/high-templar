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

    /// <summary>
    /// One bounded request (<see cref="InsertTimeout"/> covers the slot wait and the run together). The abandon/duplicate-paste rules
    /// live in <see cref="UiaInsertRunner"/> so they can be tested without UIA3.
    /// </summary>
    public Task<UiaInsertOutcome> TryInsertIntoEmptyFieldAsync(string text, Func<bool> targetStillForeground, CancellationToken ct) =>
        UiaInsertRunner.RunAsync(worker, a => a.FocusedElement() is { } el ? new FlaElement(el) : null, text, targetStillForeground, InsertTimeout, ct);

    public UiaInsertOutcome TryInsertIntoEmptyField(string text) =>
        TryInsertIntoEmptyFieldAsync(text, static () => true, CancellationToken.None).GetAwaiter().GetResult();

    public void Dispose() => worker.Dispose();

    sealed class FlaElement(AutomationElement el) : IUiaFocusedElement
    {
        public bool TryGetIsPassword(out bool isPassword) => el.Properties.IsPassword.TryGetValue(out isPassword);
        public string ControlType => el.Properties.ControlType.ValueOrDefault.ToString();
        public bool ValuePatternSupported => el.Patterns.Value.IsSupported;
        public bool TryGetReadOnly(out bool readOnly) => el.Patterns.Value.Pattern.IsReadOnly.TryGetValue(out readOnly);
        // ValueOrDefault would turn an unreadable value into null, which the caller reads as "empty" and then overwrites the user's text.
        public string? ReadValue() => UiaLogic.ValueOrThrow(el.Patterns.Value.Pattern.Value.TryGetValue(out string? v), v);
        public void SetValue(string text) => el.Patterns.Value.Pattern.SetValue(text);
    }
}
