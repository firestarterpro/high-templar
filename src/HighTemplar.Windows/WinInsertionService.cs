using HighTemplar.Engine;

namespace HighTemplar.Windows;

/// <summary>Everything WinInsertionService touches outside itself, so the pre-send guards and timeouts are testable with fakes and a fake clock.</summary>
internal sealed class InsertionSeams
{
    public Func<int, bool> KeyDown { get; init; } = vk => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
    public Func<nint> Foreground { get; init; } = Native.GetForegroundWindow;
    public Func<PasteChord, bool> SendChord { get; init; } = chord => KeyboardGuard.SendChord(chord);
    /// <summary>Cheap Win32 read of the focused control of a top-level window (no UI Automation, no cross-process wait): its key and whether it is an ES_PASSWORD edit.</summary>
    public Func<nint, (string Key, bool Password)> FocusedControl { get; init; } = WinTargetService.FocusedControl;
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;
    /// <summary>How long to wait for physically held Alt/Shift/Win (and Ctrl when the chord has none) to be released before pasting.</summary>
    public TimeSpan ModifierWait { get; init; } = TimeSpan.FromMilliseconds(400);
    /// <summary>How long the target gets to read the clipboard after the paste keystroke before the previous clipboard text is put back.</summary>
    public TimeSpan RestoreDelay { get; init; } = TimeSpan.FromMilliseconds(400);
    public TimeSpan ModifierPoll { get; init; } = TimeSpan.FromMilliseconds(10);
    /// <summary>
    /// Safety net around an inserter that does not bound itself. It must stay longer than the inserter's own single bound
    /// (<c>FlaUiaProbe.InsertTimeout</c>, 2 s for slot wait and run together) so the inserter's own, precise answer arrives first.
    /// </summary>
    public TimeSpan UiaTimeout { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>After the outer bound fires the request is cancelled; this is how long to wait for the inserter to say whether it had written.</summary>
    public TimeSpan UiaCancelGrace { get; init; } = TimeSpan.FromMilliseconds(500);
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

    /// <summary>
    /// Key events for the chord: modifiers down, key down, key up, modifiers up (reverse). A modifier the user is already physically
    /// holding (<paramref name="keyDown"/>) gets neither a down nor an up event: only the missing keys are sent, so the user's key is
    /// never released under their finger. Insert is an extended key, otherwise it can be read as Numpad0.
    /// </summary>
    public static Native.Input[] BuildInputs(PasteChord chord, Func<int, bool>? keyDown = null)
    {
        var mods = ChordModifiers(chord).Where(m => keyDown is null || !keyDown(m)).ToArray();
        ushort key = chord == PasteChord.ShiftInsert ? Native.VkInsert : Native.VkV;
        uint ext = chord == PasteChord.ShiftInsert ? Native.KeyExtended : 0;
        var seq = new List<Native.Input>();
        foreach (var m in mods) seq.Add(Key(m, 0));
        seq.Add(Key(key, ext)); seq.Add(Key(key, ext | Native.KeyUp));
        foreach (var m in mods.Reverse()) seq.Add(Key(m, Native.KeyUp));
        return seq.ToArray();
    }

    /// <summary>
    /// The key-up events that undo what a partially accepted injection left pressed (<paramref name="accepted"/> events went in).
    /// Only keys that this sequence itself pressed and did not release are included, never a key the user holds.
    /// </summary>
    public static Native.Input[] Rollback(Native.Input[] seq, int accepted)
    {
        var pressed = new List<(ushort Vk, uint Ext)>();
        for (int i = 0; i < Math.Min(accepted, seq.Length); i++)
        {
            var ki = seq[i].Ki;
            if ((ki.Flags & Native.KeyUp) == 0) pressed.Add((ki.Vk, ki.Flags & Native.KeyExtended));
            else pressed.Remove(pressed.LastOrDefault(p => p.Vk == ki.Vk));
        }
        pressed.Reverse();
        return pressed.Select(p => Key(p.Vk, p.Ext | Native.KeyUp)).ToArray();
    }

    /// <summary>Sends the chord and returns false when Windows did not accept every key event (SendInput returns the count injected); a partial injection is undone.</summary>
    public static bool SendChord(PasteChord chord, Func<int, bool>? keyDown = null)
    {
        keyDown ??= vk => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
        var seq = BuildInputs(chord, keyDown);
        int size = System.Runtime.InteropServices.Marshal.SizeOf<Native.Input>();
        uint sent = Native.SendInput((uint)seq.Length, seq, size);
        if (sent == seq.Length) return true;
        var undo = Rollback(seq, (int)sent);
        if (undo.Length > 0) Native.SendInput((uint)undo.Length, undo, size); // never leave Ctrl or Shift stuck down
        return false;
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
            // UIA writes into the system-wide focused element at the moment the worker runs: the foreground window must still be the
            // destination now, and the inserter checks it again right before its write.
            Func<bool> stillTarget = () => seams.Foreground() == (nint)current.WindowHandle;
            if (!stillTarget())
                return await HeldAsync(request.Text, ReasonCode.TargetWindowChanged, TargetEvaluator.Explain(ReasonCode.TargetWindowChanged) + " Nothing was written.", ct);
            bool nonTextBefore = clipboard.HasNonTextContent();
            var written = await TryUiaAsync(request.Text, stillTarget, ct);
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
        // Previous plain text, taken only when the policy will put it back (never over images, files or rich content).
        // The previous clipboard (text, HTML, images, files) is copied whole; if that cannot be done faithfully the dictated text is kept instead.
        var preserved = request.Policy == ClipboardPolicy.PreservePreviousText && plan.Strategy != InsertionStrategy.CopyOnly
            ? await clipboard.TryPreserveAsync(ct) : null;
        bool wantRestore = preserved is not null;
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
        // Control-level re-check, still without UI Automation (a cross-process wait has no place directly before keystrokes): focus can
        // move to another control of the same window, for example to a password box of a classic dialog, while the clipboard and modifier waits ran.
        var (controlKey, controlIsPassword) = seams.FocusedControl((nint)current.WindowHandle);
        if (controlIsPassword)
            return new(InsertionOutcome.Refused, ReasonCode.TargetProtectedField, InsertionStrategy.None,
                Message: TargetEvaluator.Explain(ReasonCode.TargetProtectedField) + " Focus moved to a password field after the text was copied, so it is still on the clipboard: clear it if it is sensitive.");
        if (current.ControlKey.Length > 0 && controlKey.Length > 0 && controlKey != current.ControlKey)
            return new(InsertionOutcome.Held, ReasonCode.TargetControlChanged, InsertionStrategy.CopyOnly,
                Message: TargetEvaluator.Explain(ReasonCode.TargetControlChanged) + " Nothing was pasted. The text is on the clipboard.");

        if (!seams.SendChord(plan.Chord))
            return new(InsertionOutcome.CopiedOnly, ReasonCode.InsertionFailed, plan.Strategy,
                Message: "Windows blocked the paste keystrokes (the destination may run as administrator). The text is on the clipboard: press Ctrl+V.");
        if (wantRestore)
        {
            // Give the target a moment to read the clipboard, then put the previous text back, but only if nothing else changed the clipboard meanwhile.
            uint written = clipboard.Sequence;
            await seams.Delay(seams.RestoreDelay, CancellationToken.None);
            if (clipboard.Sequence == written)
            {
                bool restored = await clipboard.TryRestoreAsync(preserved!, CancellationToken.None);
                if (restored) return new(InsertionOutcome.Unconfirmed, ReasonCode.None, plan.Strategy, ReasonCode.ClipboardRestored, "Pasted. Your previous clipboard was put back.");
            }
        }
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

    /// <summary>
    /// A cross-process UIA write can hang inside the target's provider; it must not hold the process-wide gate forever. The inserter
    /// bounds itself first (one deadline); this outer bound is the safety net. When it fires the request is cancelled, so an inserter
    /// that has not written yet never will, and the inserter's own answer is used when it arrives within a short grace.
    /// A synchronous-only inserter cannot be cancelled: after the outer bound its outcome is unknown (WrittenUnverified).
    /// </summary>
    async Task<UiaInsertOutcome> TryUiaAsync(string text, Func<bool> stillTarget, CancellationToken ct)
    {
        using var callCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<UiaInsertOutcome> call = uia is IUiaInserterAsync a
            ? a.TryInsertIntoEmptyFieldAsync(text, stillTarget, callCts.Token)
            : Task.Run(() => uia!.TryInsertIntoEmptyField(text));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var finished = await Task.WhenAny(call, Task.Delay(seams.UiaTimeout, stop.Token));
        if (finished == call) { stop.Cancel(); return await Settled(call, ct); }
        ct.ThrowIfCancellationRequested();
        callCts.Cancel();
        using var graceStop = new CancellationTokenSource();
        var graced = await Task.WhenAny(call, Task.Delay(seams.UiaCancelGrace, graceStop.Token));
        if (graced == call) { graceStop.Cancel(); return await Settled(call, ct); }
        _ = call.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        return UiaInsertOutcome.WrittenUnverified; // never answered: the field may hold the text, so never paste it again
    }

    static async Task<UiaInsertOutcome> Settled(Task<UiaInsertOutcome> call, CancellationToken ct)
    {
        UiaInsertOutcome outcome;
        try { outcome = await call; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return UiaInsertOutcome.Failed; } // contract: an inserter that throws did not write
        // Cancelled by the caller before anything was written: honour the cancellation instead of pasting.
        if (outcome != UiaInsertOutcome.WrittenUnverified && outcome != UiaInsertOutcome.Confirmed) ct.ThrowIfCancellationRequested();
        return outcome;
    }
}
