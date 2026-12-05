using HighTemplar.Engine;

namespace HighTemplar.Windows;

/// <summary>
/// Executes what <see cref="InsertionPlanner"/> decides. Clipboard paste cannot prove the target consumed the text, so it reports
/// Unconfirmed; only UIA value writes (not implemented yet) may report Confirmed. The clipboard is restored only after a confirmed
/// insertion, so with paste strategies the dictated text normally stays on the clipboard for recovery.
/// </summary>
public sealed class WinInsertionService(ITargetService targets, ClipboardAccess clipboard, IEnumerable<AppProfile>? profiles = null) : IInsertionService
{
    public async Task<InsertionResult> InsertAsync(InsertionRequest request, CancellationToken ct)
    {
        var profile = AppProfiles.Find(request.Target.ProcessName, profiles);
        var plan = InsertionPlanner.Plan(request.Target, profile, request.Policy);
        if (plan.Refused) return new(InsertionOutcome.Refused, plan.Reason, InsertionStrategy.None, Message: plan.Explanation);

        var current = await targets.ObserveAsync(request.Target, ct);
        var changed = TargetEvaluator.Evaluate(request.Target, current);
        if (changed != ReasonCode.None)
            return Held(request.Text, changed, TargetEvaluator.Explain(changed));

        var before = clipboard.Capture();
        if (!clipboard.TryWrite(request.Text))
            return new(InsertionOutcome.Failed, ReasonCode.InsertionFailed, plan.Strategy, Message: "The clipboard was busy; text was not placed.");

        if (plan.Strategy == InsertionStrategy.CopyOnly)
            return new(InsertionOutcome.CopiedOnly, plan.Reason, plan.Strategy, Message: plan.Explanation);

        SendChord(plan.Chord);
        var decision = ClipboardPolicies.Decide(request.Policy, before.HadNonTextContent, InsertionOutcome.Unconfirmed);
        return new(InsertionOutcome.Unconfirmed, ReasonCode.None, plan.Strategy, decision.Reason, decision.Explanation);
    }

    public Task<InsertionResult> CopyAsync(string text, CancellationToken ct) =>
        Task.FromResult(clipboard.TryWrite(text)
            ? new InsertionResult(InsertionOutcome.CopiedOnly, ReasonCode.CopiedOnly, InsertionStrategy.CopyOnly)
            : new InsertionResult(InsertionOutcome.Failed, ReasonCode.InsertionFailed, InsertionStrategy.CopyOnly));

    InsertionResult Held(string text, ReasonCode reason, string why)
    {
        clipboard.TryWrite(text); // keep it recoverable
        return new(InsertionOutcome.Held, reason, InsertionStrategy.CopyOnly, Message: why);
    }

    static void SendChord(PasteChord chord)
    {
        ushort[] mods = chord switch { PasteChord.CtrlShiftV => [Native.VkControl, Native.VkShift], PasteChord.ShiftInsert => [Native.VkShift], _ => [Native.VkControl] };
        ushort key = chord == PasteChord.ShiftInsert ? Native.VkInsert : Native.VkV;
        var seq = new List<Native.Input>();
        foreach (var m in mods) seq.Add(Key(m, false));
        seq.Add(Key(key, false)); seq.Add(Key(key, true));
        foreach (var m in mods.Reverse()) seq.Add(Key(m, true));
        Native.SendInput((uint)seq.Count, seq.ToArray(), System.Runtime.InteropServices.Marshal.SizeOf<Native.Input>());
    }

    static Native.Input Key(ushort vk, bool up) => new() { Type = Native.InputKeyboard, Ki = new() { Vk = vk, Flags = up ? Native.KeyUp : 0 } };
}
