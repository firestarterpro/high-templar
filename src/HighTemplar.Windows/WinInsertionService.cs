using HighTemplar.Engine;

namespace HighTemplar.Windows;

/// <summary>
/// Executes what <see cref="InsertionPlanner"/> decides. Clipboard paste cannot prove the target consumed the text, so it reports
/// Unconfirmed; only a UIA value write into an empty field, read back, may report Confirmed. A failed or inapplicable UIA write falls back to Ctrl+V paste. The clipboard is restored only after a confirmed
/// insertion, so with paste strategies the dictated text normally stays on the clipboard for recovery.
/// </summary>
public sealed class WinInsertionService(ITargetService targets, ClipboardAccess clipboard, IEnumerable<AppProfile>? profiles = null, IUiaInserter? uia = null) : IInsertionService
{
    // The clipboard and the keyboard queue are process-wide: a dictation take, a surface insertion and a recovery insertion must never interleave.
    readonly SemaphoreSlim gate = new(1, 1);

    public async Task<InsertionResult> InsertAsync(InsertionRequest request, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { return await InsertCoreAsync(request, ct); }
        finally { gate.Release(); }
    }

    async Task<InsertionResult> InsertCoreAsync(InsertionRequest request, CancellationToken ct)
    {
        var profile = AppProfiles.Find(request.Target.ProcessName, profiles);
        var plan = InsertionPlanner.Plan(request.Target, profile, request.Policy);
        if (plan.Refused) return new(InsertionOutcome.Refused, plan.Reason, InsertionStrategy.None, Message: plan.Explanation);

        var current = await targets.ObserveAsync(request.Target, ct);
        var changed = TargetEvaluator.Evaluate(request.Target, current);
        // The field can turn into a protected one between the caller's check and now. That is a refusal, not a hold: nothing is typed and,
        // as in the planner, nothing is put on the clipboard either.
        if (changed == ReasonCode.TargetProtectedField)
            return new(InsertionOutcome.Refused, changed, InsertionStrategy.None, Message: TargetEvaluator.Explain(changed));
        if (TargetEvaluator.IsDegradable(changed))
            plan = plan with { Strategy = InsertionStrategy.CopyOnly, Chord = PasteChord.None, Reason = changed, Explanation = TargetEvaluator.Explain(changed) };
        else if (changed != ReasonCode.None)
            return Held(request.Text, changed, TargetEvaluator.Explain(changed));

        if (plan.Strategy == InsertionStrategy.UiaValue && uia is not null)
        {
            var written = uia.TryInsertIntoEmptyField(request.Text);
            if (written == UiaInsertOutcome.Confirmed)
                return new(InsertionOutcome.Confirmed, ReasonCode.None, InsertionStrategy.UiaValue, Message: "Written through UI Automation and read back.");
            plan = plan with { Strategy = InsertionStrategy.ClipboardPaste, Chord = PasteChord.CtrlV };
        }
        else if (plan.Strategy == InsertionStrategy.UiaValue)
            plan = plan with { Strategy = InsertionStrategy.ClipboardPaste, Chord = PasteChord.CtrlV };

        var before = clipboard.Capture();
        if (!clipboard.TryWrite(request.Text))
            return new(InsertionOutcome.Failed, ReasonCode.InsertionFailed, plan.Strategy, Message: "The clipboard was busy; text was not placed.");

        if (plan.Strategy == InsertionStrategy.CopyOnly)
            return new(InsertionOutcome.CopiedOnly, plan.Reason, plan.Strategy, Message: plan.Explanation);

        if (!SendChord(plan.Chord))
            return new(InsertionOutcome.CopiedOnly, ReasonCode.InsertionFailed, plan.Strategy,
                Message: "Windows blocked the paste keystrokes (the destination may run as administrator). The text is on the clipboard: press Ctrl+V.");
        var decision = ClipboardPolicies.Decide(request.Policy, before.HadNonTextContent, InsertionOutcome.Unconfirmed);
        return new(InsertionOutcome.Unconfirmed, ReasonCode.None, plan.Strategy, decision.Reason, decision.Explanation);
    }

    public async Task<InsertionResult> CopyAsync(string text, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            return clipboard.TryWrite(text)
                ? new InsertionResult(InsertionOutcome.CopiedOnly, ReasonCode.CopiedOnly, InsertionStrategy.CopyOnly)
                : new InsertionResult(InsertionOutcome.Failed, ReasonCode.InsertionFailed, InsertionStrategy.CopyOnly);
        }
        finally { gate.Release(); }
    }

    InsertionResult Held(string text, ReasonCode reason, string why)
    {
        clipboard.TryWrite(text); // keep it recoverable
        return new(InsertionOutcome.Held, reason, InsertionStrategy.CopyOnly, Message: why);
    }

    /// <summary>Sends the chord and returns false when Windows did not accept every key event (SendInput returns the count injected).</summary>
    static bool SendChord(PasteChord chord)
    {
        ushort[] mods = chord switch { PasteChord.CtrlShiftV => [Native.VkControl, Native.VkShift], PasteChord.ShiftInsert => [Native.VkShift], _ => [Native.VkControl] };
        ushort key = chord == PasteChord.ShiftInsert ? Native.VkInsert : Native.VkV;
        var seq = new List<Native.Input>();
        foreach (var m in mods) seq.Add(Key(m, false));
        seq.Add(Key(key, false)); seq.Add(Key(key, true));
        foreach (var m in mods.Reverse()) seq.Add(Key(m, true));
        uint sent = Native.SendInput((uint)seq.Count, seq.ToArray(), System.Runtime.InteropServices.Marshal.SizeOf<Native.Input>());
        return sent == seq.Count;
    }

    static Native.Input Key(ushort vk, bool up) => new() { Type = Native.InputKeyboard, Ki = new() { Vk = vk, Flags = up ? Native.KeyUp : 0 } };
}
