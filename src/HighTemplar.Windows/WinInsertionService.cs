using HighTemplar.Engine;

namespace HighTemplar.Windows;

/// <summary>Everything WinInsertionService touches outside itself, so the pre-send guards and timeouts are testable with fakes and a fake clock.</summary>
internal sealed class InsertionSeams
{
    public Func<int, bool> KeyDown { get; init; } = vk => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
    public Func<nint> Foreground { get; init; } = Native.GetForegroundWindow;
    public Func<PasteChord, bool> SendChord { get; init; } = KeyboardGuard.SendChord;
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;
    /// <summary>How long to wait for physically held Alt/Shift/Win (and Ctrl when the chord has none) to be released before pasting.</summary>
    public TimeSpan ModifierWait { get; init; } = TimeSpan.FromMilliseconds(400);
    public TimeSpan ModifierPoll { get; init; } = TimeSpan.FromMilliseconds(10);
    /// <summary>A UI Automation write that has not returned by now is abandoned (the field may or may not hold the text).</summary>
    public TimeSpan UiaTimeout { get; init; } = TimeSpan.FromSeconds(3);
}

/// <summary>Pure keyboard-state helpers for the paste chord.</summary>
internal static class KeyboardGuard
{
    static readonly ushort[] Modifiers = [Native.VkControl, Native.VkShift, Native.VkMenu, Native.VkLWin, Native.VkRWin];

    public static ushort[] ChordModifiers(PasteChord chord) =>
        chord switch { PasteChord.CtrlShiftV => [Native.VkControl, Native.VkShift], PasteChord.ShiftInsert => [Native.VkShift], _ => [Native.VkControl] };

    /// <summary>Modifier keys physically down that are NOT part of the chord. Injecting the chord with one of them held would arrive as a different shortcut (Ctrl+Alt+V).</summary>
    public static List<ushort> HeldExtraModifiers(PasteChord chord, Func<int, bool> keyDown)
    {
        var own = ChordModifiers(chord);
        return Modifiers.Where(m => !own.Contains(m) && keyDown(m)).ToList();
    }

    public static string Describe(IEnumerable<ushort> held) =>
        string.Join(", ", held.Select(m => m switch { Native.VkControl => "Ctrl", Native.VkShift => "Shift", Native.VkMenu => "Alt", _ => "Windows" }).Distinct());

    public static string ChordName(PasteChord chord) => chord switch { PasteChord.CtrlShiftV => "Ctrl+Shift+V", PasteChord.ShiftInsert => "Shift+Insert", _ => "Ctrl+V" };

    /// <summary>Key events for the chord: modifiers down, key down, key up, modifiers up (reverse). Insert is an extended key, otherwise it can be read as Numpad0.</summary>
    public static Native.Input[] BuildInputs(PasteChord chord)
    {
        var mods = ChordModifiers(chord);
        ushort key = chord == PasteChord.ShiftInsert ? Native.VkInsert : Native.VkV;
        uint ext = chord == PasteChord.ShiftInsert ? Native.KeyExtended : 0;
        var seq = new List<Native.Input>();
        foreach (var m in mods) seq.Add(Key(m, 0));
        seq.Add(Key(key, ext)); seq.Add(Key(key, ext | Native.KeyUp));
        foreach (var m in mods.Reverse()) seq.Add(Key(m, Native.KeyUp));
        return seq.ToArray();
    }

    /// <summary>Sends the chord and returns false when Windows did not accept every key event (SendInput returns the count injected).</summary>
    public static bool SendChord(PasteChord chord)
    {
        var seq = BuildInputs(chord);
        uint sent = Native.SendInput((uint)seq.Length, seq, System.Runtime.InteropServices.Marshal.SizeOf<Native.Input>());
        return sent == seq.Length;
    }

    static Native.Input Key(ushort vk, uint flags) => new() { Type = Native.InputKeyboard, Ki = new() { Vk = vk, Flags = flags } };
}

/// <summary>
/// Executes what <see cref="InsertionPlanner"/> decides. Clipboard paste cannot prove the target consumed the text, so it reports
/// Unconfirmed; only a UIA value write into an empty field, read back, may report Confirmed. A UIA write that was NOT performed
/// (not applicable, or failed before writing) falls back to Ctrl+V paste; a write that may have landed but could not be verified
/// is never pasted a second time. The clipboard is restored only after a confirmed insertion, so with paste strategies the
/// dictated text normally stays on the clipboard for recovery. Right before keystrokes are injected, held modifier keys and the
/// foreground window are checked again.
/// </summary>
public sealed class WinInsertionService : IInsertionService
{
    // The clipboard and the keyboard queue are process-wide: a dictation take, a surface insertion and a recovery insertion must never interleave.
    readonly SemaphoreSlim gate = new(1, 1);
    readonly ITargetService targets;
    readonly ClipboardAccess clipboard;
    readonly IEnumerable<AppProfile>? profiles;
    readonly IUiaInserter? uia;
    readonly InsertionSeams seams;

    public WinInsertionService(ITargetService targets, ClipboardAccess clipboard, IEnumerable<AppProfile>? profiles = null, IUiaInserter? uia = null)
        : this(targets, clipboard, profiles, uia, null) { }

    internal WinInsertionService(ITargetService targets, ClipboardAccess clipboard, IEnumerable<AppProfile>? profiles, IUiaInserter? uia, InsertionSeams? seams)
    {
        this.targets = targets; this.clipboard = clipboard; this.profiles = profiles; this.uia = uia; this.seams = seams ?? new InsertionSeams();
    }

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

        // Second observation on purpose: the caller's check can be stale by now, and this one is the TOCTOU guard (it also hands focus
        // back from High Templar to the destination for callers that did not do that themselves).
        var current = await targets.ObserveAsync(request.Target, ct);
        var changed = TargetEvaluator.Evaluate(request.Target, current);
        // The field can turn into a protected one between the caller's check and now. That is a refusal, not a hold: nothing is typed and,
        // as in the planner, nothing is put on the clipboard either.
        if (changed == ReasonCode.TargetProtectedField)
            return new(InsertionOutcome.Refused, changed, InsertionStrategy.None, Message: TargetEvaluator.Explain(changed));
        if (TargetEvaluator.IsDegradable(changed))
            plan = plan with { Strategy = InsertionStrategy.CopyOnly, Chord = PasteChord.None, Reason = changed, Explanation = TargetEvaluator.Explain(changed) };
        else if (changed != ReasonCode.None)
            return await HeldAsync(request.Text, changed, TargetEvaluator.Explain(changed), ct);

        if (plan.Strategy == InsertionStrategy.UiaValue && uia is not null)
        {
            bool nonTextBefore = clipboard.HasNonTextContent();
            var written = await TryUiaAsync(request.Text, ct);
            if (written == UiaInsertOutcome.Confirmed)
                return new(InsertionOutcome.Confirmed, ReasonCode.None, InsertionStrategy.UiaValue, Message: "Written through UI Automation and read back.");
            if (written == UiaInsertOutcome.WrittenUnverified)
            {
                // The text may already be in the field. Pasting it again could duplicate it, so no keystrokes: keep a copy for recovery only.
                bool copied = await clipboard.TryWriteAsync(request.Text, true, ct);
                var d = ClipboardPolicies.Decide(request.Policy, nonTextBefore, InsertionOutcome.Unconfirmed);
                return new(InsertionOutcome.Unconfirmed, ReasonCode.None, InsertionStrategy.UiaValue, d.Reason,
                    "The text was written through UI Automation but Windows could not confirm it (or did not answer in time). It was not pasted again, to avoid duplicates. "
                    + (copied ? "A copy is on the clipboard." : "The clipboard was busy; use transcript recovery to copy it."));
            }
            plan = plan with { Strategy = InsertionStrategy.ClipboardPaste, Chord = PasteChord.CtrlV };
        }
        else if (plan.Strategy == InsertionStrategy.UiaValue)
            plan = plan with { Strategy = InsertionStrategy.ClipboardPaste, Chord = PasteChord.CtrlV };

        bool hadNonText = clipboard.HasNonTextContent(); // metadata only: no open, no text copy
        if (!await clipboard.TryWriteAsync(request.Text, true, ct))
            return new(InsertionOutcome.Failed, ReasonCode.InsertionFailed, plan.Strategy,
                Message: plan.Strategy == InsertionStrategy.CopyOnly
                    ? "The clipboard was busy, so the text was not copied. Use transcript recovery to copy it."
                    : "The clipboard was busy; text was not placed.");

        if (plan.Strategy == InsertionStrategy.CopyOnly)
            return new(InsertionOutcome.CopiedOnly, plan.Reason, plan.Strategy, Message: plan.Explanation);

        // Pre-send guard, directly before the keystrokes (clipboard retries and the modifier wait can take a while).
        var held = await WaitForModifiersAsync(plan.Chord, ct);
        if (held.Count > 0)
            return new(InsertionOutcome.CopiedOnly, ReasonCode.InsertionFailed, plan.Strategy,
                Message: $"A modifier key ({KeyboardGuard.Describe(held)}) was still held down, so nothing was pasted. The text is on the clipboard: release the keys and press {KeyboardGuard.ChordName(plan.Chord)}.");
        if (seams.Foreground() != (nint)current.WindowHandle)
            return new(InsertionOutcome.Held, ReasonCode.TargetWindowChanged, InsertionStrategy.CopyOnly,
                Message: TargetEvaluator.Explain(ReasonCode.TargetWindowChanged) + " Nothing was pasted. The text is on the clipboard.");

        if (!seams.SendChord(plan.Chord))
            return new(InsertionOutcome.CopiedOnly, ReasonCode.InsertionFailed, plan.Strategy,
                Message: "Windows blocked the paste keystrokes (the destination may run as administrator). The text is on the clipboard: press Ctrl+V.");
        var decision = ClipboardPolicies.Decide(request.Policy, hadNonText, InsertionOutcome.Unconfirmed);
        return new(InsertionOutcome.Unconfirmed, ReasonCode.None, plan.Strategy, decision.Reason, decision.Explanation);
    }

    public async Task<InsertionResult> CopyAsync(string text, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            return await clipboard.TryWriteAsync(text, true, ct)
                ? new InsertionResult(InsertionOutcome.CopiedOnly, ReasonCode.CopiedOnly, InsertionStrategy.CopyOnly)
                : new InsertionResult(InsertionOutcome.Failed, ReasonCode.InsertionFailed, InsertionStrategy.CopyOnly,
                    Message: "The clipboard was busy, so the text was not copied. Use transcript recovery to copy it.");
        }
        finally { gate.Release(); }
    }

    async Task<InsertionResult> HeldAsync(string text, ReasonCode reason, string why, CancellationToken ct)
    {
        bool copied = await clipboard.TryWriteAsync(text, true, ct); // keep it recoverable
        return new(InsertionOutcome.Held, reason, InsertionStrategy.CopyOnly,
            Message: copied ? why : why + " The text could not be copied to the clipboard; use transcript recovery.");
    }

    /// <summary>
    /// Waits (bounded, without blocking the caller) until no unrelated modifier is physically held. Never sends key-ups for keys the
    /// user is holding. Returns the keys still held when the wait ran out (empty when it is safe to send).
    /// </summary>
    async Task<List<ushort>> WaitForModifiersAsync(PasteChord chord, CancellationToken ct)
    {
        var held = KeyboardGuard.HeldExtraModifiers(chord, seams.KeyDown);
        for (var waited = TimeSpan.Zero; held.Count > 0 && waited < seams.ModifierWait; waited += seams.ModifierPoll)
        {
            await seams.Delay(seams.ModifierPoll, ct);
            held = KeyboardGuard.HeldExtraModifiers(chord, seams.KeyDown);
        }
        return held;
    }

    /// <summary>A cross-process UIA write can hang inside the target's provider; it must not hold the process-wide gate forever.</summary>
    async Task<UiaInsertOutcome> TryUiaAsync(string text, CancellationToken ct)
    {
        Task<UiaInsertOutcome> call = uia is IUiaInserterAsync a ? a.TryInsertIntoEmptyFieldAsync(text, ct) : Task.Run(() => uia!.TryInsertIntoEmptyField(text));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var finished = await Task.WhenAny(call, Task.Delay(seams.UiaTimeout, stop.Token));
        if (finished == call)
        {
            stop.Cancel();
            try { return await call; } catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; } catch (Exception) { return UiaInsertOutcome.Failed; }
        }
        ct.ThrowIfCancellationRequested();
        _ = call.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        return UiaInsertOutcome.WrittenUnverified; // abandoned mid-write: the field may hold the text, so never paste it again
    }
}
