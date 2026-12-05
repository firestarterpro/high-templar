using System.Collections.ObjectModel;
using HighTemplar.Engine;

namespace HighTemplar.ViewModels;

/// <summary>Source of insertion attempts made this session, including refused and held ones. Adapter over IInsertionTransactionLog.</summary>
public interface IRecoveryTransactions
{
    IReadOnlyList<InsertionTransaction> Recent(int count);
    /// <summary>Puts text on the clipboard without any key input.</summary>
    Task<string> CopyTextAsync(string text);
}

/// <summary>
/// One insertion attempt that needs attention. For a protected (password) destination <see cref="IsProtected"/> is true, the preview is a
/// fixed mask and <see cref="Text"/> is empty: the dictated text is not kept by the view model, shown or copyable.
/// </summary>
public sealed record RecoveryTransaction(Guid TakeId, InsertionOutcome Outcome, string Explanation, string Preview, string Text, bool IsProtected = false)
{
    public bool CanCopy => !IsProtected && Text.Length > 0;
}

public sealed class RecoveryTransactionsAdapter(IInsertionTransactionLog log, IInsertionService insertion) : IRecoveryTransactions
{
    public IReadOnlyList<InsertionTransaction> Recent(int count) => log.Recent(count);
    public async Task<string> CopyTextAsync(string text)
    {
        var r = await insertion.CopyAsync(text, default);
        return r.Outcome == InsertionOutcome.CopiedOnly ? "Copied" : "The clipboard was busy; try again.";
    }
}

public sealed record RecoveryItem(Guid Id, DateTimeOffset Captured, DictationMode Mode, InsertionOutcome Outcome, string Explanation);

/// <summary>
/// Transcript recovery screen: lists recent takes whose insertion is not confirmed, so text is never lost just because a paste could
/// not be proven. Unconfirmed is listed too: a paste cannot prove the target consumed the text, and the owner decides.
/// </summary>
public sealed class RecoveryViewModel(ITakeActions takes, IRecoveryTransactions? transactions = null) : ObservableBase
{
    /// <summary>This session's attempts that need attention, newest first. Text is kept in memory only; it is never persisted or logged.</summary>
    public ObservableCollection<RecoveryTransaction> Attempts { get; } = [];

    public ObservableCollection<RecoveryItem> Items { get; } = [];
    string message = "";
    public string Message { get => message; private set => Set(ref message, value); }

    public static bool NeedsRecovery(InsertionOutcome o) => o is InsertionOutcome.Unconfirmed or InsertionOutcome.Held or InsertionOutcome.CopiedOnly
        or InsertionOutcome.Failed or InsertionOutcome.Refused or InsertionOutcome.NotAttempted;

    public static string Explain(InsertionOutcome o) => o switch
    {
        InsertionOutcome.Unconfirmed => "Pasted, but nothing confirms the app took it.",
        InsertionOutcome.Held => "Held back because the destination changed. The text is on your clipboard.",
        InsertionOutcome.CopiedOnly => "Copied to the clipboard only.",
        InsertionOutcome.Failed => "Insertion failed.",
        InsertionOutcome.Refused => "Refused for this destination.",
        InsertionOutcome.NotAttempted => "Not inserted yet.",
        _ => ""
    };

    public async Task RefreshAsync()
    {
        Items.Clear();
        foreach (var t in await takes.ListAsync())
            if (NeedsRecovery(t.LastInsertion)) Items.Add(new(t.Id, t.Captured, t.Mode, t.LastInsertion, Explain(t.LastInsertion)));
        Attempts.Clear();
        if (transactions is not null)
            foreach (var t in transactions.Recent(10).Where(t => t.NeedsRecovery))
                Attempts.Add(IsProtectedAttempt(t)
                    ? new(t.TakeId, t.Outcome, $"{Explain(t.Outcome)} ({t.Reason})", ProtectedPlaceholder, "", IsProtected: true)
                    : new(t.TakeId, t.Outcome, $"{Explain(t.Outcome)} ({t.Reason})",
                        t.RecoveryText.Length > 80 ? t.RecoveryText[..80] + "..." : t.RecoveryText, t.RecoveryText));
        int n = Items.Count + Attempts.Count;
        Message = n == 0 ? "Nothing to recover: your recent takes were inserted." : $"{Items.Count} take(s) and {Attempts.Count} attempt(s) can be recovered.";
    }

    /// <summary>Shown in place of text that was meant for a password field.</summary>
    public const string ProtectedPlaceholder = "****** (hidden: password field)";

    /// <summary>A protected destination, however the log recorded it: the observed target says so, or the refusal reason does.</summary>
    static bool IsProtectedAttempt(InsertionTransaction t) => t.Target.IsProtectedField || t.Reason == ReasonCode.TargetProtectedField;

    public async Task CopyAttemptAsync(int index)
    {
        if (transactions is null || index < 0 || index >= Attempts.Count) return;
        var attempt = Attempts[index];
        if (!attempt.CanCopy) { Message = attempt.IsProtected ? "Text meant for a password field is never shown or copied." : "There is no text to copy."; return; }
        Message = await transactions.CopyTextAsync(attempt.Text);
    }

    public async Task CopyAsync(Guid id, bool raw = false) => Message = await takes.CopyAsync(id, raw);
    public async Task InsertAsync(Guid id, bool raw = false) { Message = await takes.InsertAsync(id, raw); await RefreshAsync(); }
}

public sealed record TrayMenuItem(string Title, string Command, bool Enabled = true, bool Checked = false);

/// <summary>Tray menu content and the close-to-tray rule, kept free of any Windows type so they are tested here.</summary>
public sealed class TrayViewModel(IDictationControl dictation)
{
    public bool CloseToTray { get; set; } = true;

    public IReadOnlyList<TrayMenuItem> BuildMenu()
    {
        var items = new List<TrayMenuItem>
        {
            new(dictation.State == DictationState.Idle ? "Start dictation" : "Stop dictation", "toggle"),
            new("Cancel dictation", "cancel", dictation.State is not DictationState.Idle),
            new("Invocation palette", "palette"),
            new("Open Command Center", "open"),
            new("Recover a take", "recovery"),
            new("Settings", "settings"),
            new("Diagnostics", "diagnostics"),
        };
        items.Add(new("Quit", "quit"));
        return items;
    }

    /// <summary>True when closing the window should hide it to the tray instead of exiting. Never hides while dictation is mid-flight in a way the owner cannot see: the HUD still shows.</summary>
    public bool ShouldHideOnClose(bool quitRequested) => CloseToTray && !quitRequested;

    /// <summary>
    /// True when closing the window should quit the app: the tray is not available, so there is no icon to bring a hidden window back from,
    /// and a closed window would leave the HUD and hotkeys running with no way to quit.
    /// </summary>
    public bool ShouldQuitOnClose(bool quitRequested) => !quitRequested && !CloseToTray;

    /// <summary>False after <see cref="ApplyTrayOutcome"/> was told the tray window could not be created.</summary>
    public bool TrayAvailable { get; private set; } = true;

    public const string TrayUnavailableNotice =
        "The tray icon could not be created, so closing the window quits High Templar. Ctrl+Alt+Space still starts dictation.";

    /// <summary>
    /// Records whether the tray window exists. When it does not, close-to-tray is switched off (a hidden window could never be reopened) and
    /// the returned text should be shown to the user; otherwise returns null.
    /// </summary>
    public string? ApplyTrayOutcome(bool trayCreated)
    {
        if (trayCreated) return null;
        TrayAvailable = false;
        CloseToTray = false;
        return TrayUnavailableNotice;
    }
}

/// <summary>
/// Decides whether the host may mark a UI-thread exception as handled. During startup it may not: a failure there must stay visible (the
/// process ends) instead of leaving a half-built app with a window but no tray, hotkeys or Quit. After startup a failing UI callback is
/// logged and survived.
/// </summary>
public sealed class UiFaultPolicy
{
    int finished;
    public bool StartupFinished => Volatile.Read(ref finished) != 0;
    public void MarkStartupFinished() => Interlocked.Exchange(ref finished, 1);
    public bool ShouldMarkHandled => StartupFinished;
}
