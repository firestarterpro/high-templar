using HighTemplar.Application;
using HighTemplar.Engine;
using HighTemplar.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace HighTemplar.WinUI.Controls;

public sealed record ModeRow(DictationMode Mode, string Name, string SubLabel, string TierLabel, Visibility ClipboardVisibility);
public sealed record TakeRow(Guid Id, string SlotLabel, string TimeLabel, string ModeLabel, string OutcomeLabel, bool IsProtected, Visibility ProtectedVisibility);

public sealed partial class ConsolePage : UserControl
{
    CommandCenterViewModel? vm;
    bool refreshing;

    public ConsolePage() => InitializeComponent();

    public void Bind(CommandCenterViewModel viewModel)
    {
        if (vm is not null) return;
        vm = viewModel;
        vm.PropertyChanged += (_, _) => DispatcherQueue.TryEnqueue(Mirror);
        vm.Usage.PropertyChanged += (_, _) => DispatcherQueue.TryEnqueue(Mirror);
        vm.Modes.CollectionChanged += (_, _) => DispatcherQueue.TryEnqueue(Mirror);
        vm.Takes.CollectionChanged += (_, _) => DispatcherQueue.TryEnqueue(Mirror);
        Mirror();
    }

    public void Mirror()
    {
        if (vm is null) return;
        refreshing = true;
        var modeRows = vm.Modes.Select(m => new ModeRow(
            m.Mode,
            m.Name,
            m.Tier == ModeTier.Core ? $"Logi slot {m.Slot}" : (m.Prefixes.Length > 0 ? $"Say \"{m.Prefixes[0]}\"" : "Spoken prefix"),
            m.Tier == ModeTier.Core ? "CORE" : "PREFIX",
            m.UsesClipboard ? Visibility.Visible : Visibility.Collapsed)).ToList();
        ModesList.ItemsSource = modeRows;
        var cur = vm.Modes.FirstOrDefault(m => m.IsCurrent);
        if (cur is not null) ModesList.SelectedItem = modeRows.FirstOrDefault(r => r.Mode == cur.Mode);

        var takeRows = vm.Takes.Select(t => new TakeRow(
            t.Id,
            $"#{t.Slot}",
            t.Captured.LocalDateTime.ToString("t"),
            t.Mode.ToString(),
            $"{t.Transform} · {t.LastInsertion}",
            t.IsProtected,
            t.IsProtected ? Visibility.Visible : Visibility.Collapsed)).ToList();
        TakesList.ItemsSource = takeRows;
        if (takeRows.Count > 0 && TakesList.SelectedIndex < 0) TakesList.SelectedIndex = 0;
        UpdateInsertButton();

        UsageSummary.Text = vm.Usage.Summary.ToUpperInvariant();
        AudioBar.Value = vm.Usage.AudioPercent;
        TokenBar.Value = vm.Usage.TextTokenPercent;
        RequestBar.Value = vm.Usage.TextRequestPercent;
        AudioPctText.Text = $"{vm.Usage.AudioPercent:0}%";
        TokenPctText.Text = $"{vm.Usage.TextTokenPercent:0}%";
        RequestPctText.Text = $"{vm.Usage.TextRequestPercent:0}%";

        var barBrushKey = vm.Usage.AtCap ? "StateAttentionBrush" : vm.Usage.Warn ? "StateProcessingBrush" : null;
        if (barBrushKey is not null)
        {
            var b = (Brush)Microsoft.UI.Xaml.Application.Current.Resources[barBrushKey];
            AudioBar.Foreground = b; TokenBar.Foreground = b; RequestBar.Foreground = b;
        }
        refreshing = false;
    }

    async void OnModeSelected(object s, SelectionChangedEventArgs e)
    {
        if (!refreshing && vm is not null && ModesList.SelectedItem is ModeRow m) await vm.SelectModeAsync(m.Mode);
    }

    void OnTakeSelected(object s, SelectionChangedEventArgs e) => UpdateInsertButton();

    void UpdateInsertButton()
    {
        InsertButton.IsEnabled = TakesList.SelectedItem is TakeRow r && !r.IsProtected;
    }

    Guid? SelectedTake() => TakesList.SelectedItem is TakeRow r ? r.Id : null;
    async void OnCopy(object s, RoutedEventArgs e) { if (vm is not null && SelectedTake() is { } id) await vm.CopyTakeAsync(id); }
    async void OnCopyRaw(object s, RoutedEventArgs e) { if (vm is not null && SelectedTake() is { } id) await vm.CopyTakeAsync(id, raw: true); }
    async void OnInsert(object s, RoutedEventArgs e) { if (vm is not null && SelectedTake() is { } id) await vm.InsertTakeAsync(id); }
}
