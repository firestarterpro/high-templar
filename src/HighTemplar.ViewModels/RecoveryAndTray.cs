using System.Collections.ObjectModel;
using HighTemplar.Engine;

namespace HighTemplar.ViewModels;

public sealed record RecoveryItem(Guid Id, DateTimeOffset Captured, DictationMode Mode, InsertionOutcome Outcome, string Explanation);

/// <summary>
/// Transcript recovery screen: lists recent takes whose insertion is not confirmed, so text is never lost just because a paste could
/// not be proven. Unconfirmed is listed too: a paste cannot prove the target consumed the text, and the owner decides.
/// </summary>
public sealed class RecoveryViewModel(ITakeActions takes) : ObservableBase
{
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
        Message = Items.Count == 0 ? "Nothing to recover: your recent takes were inserted." : $"{Items.Count} take(s) can be recovered.";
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
}
