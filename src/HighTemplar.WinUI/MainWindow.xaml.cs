using HighTemplar.Engine;
using HighTemplar.Application;
using HighTemplar.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace HighTemplar.WinUI;

/// <summary>Command Center. All behavior is in <see cref="CommandCenterViewModel"/> (unit tested); this file only forwards events and mirrors state.</summary>
public sealed partial class MainWindow : Window
{
    readonly CommandCenterViewModel vm;
    bool refreshing;

    public MainWindow(CommandCenterViewModel viewModel)
    {
        vm = viewModel;
        InitializeComponent();
        vm.PropertyChanged += (_, _) => DispatcherQueue.TryEnqueue(Mirror);
        vm.Usage.PropertyChanged += (_, _) => DispatcherQueue.TryEnqueue(Mirror);
        vm.Modes.CollectionChanged += (_, _) => DispatcherQueue.TryEnqueue(Mirror);
        vm.Takes.CollectionChanged += (_, _) => DispatcherQueue.TryEnqueue(Mirror);
    }

    void Mirror()
    {
        refreshing = true;
        StatusText.Text = vm.Status;
        ModesList.ItemsSource = vm.Modes.ToList();
        ModesList.SelectedItem = vm.Modes.FirstOrDefault(m => m.IsCurrent);
        TakesList.ItemsSource = vm.Takes.Select(t => $"{t.Slot}  {t.Captured.LocalDateTime:t}  {t.Mode}  {t.LastInsertion}").ToList();
        UsageSummary.Text = vm.Usage.Summary;
        AudioBar.Value = vm.Usage.AudioPercent;
        TokenBar.Value = vm.Usage.TextTokenPercent;
        refreshing = false;
    }

    async void OnToggle(object s, RoutedEventArgs e) => await vm.ToggleAsync();
    async void OnCancel(object s, RoutedEventArgs e) => await vm.CancelAsync();
    async void OnModeSelected(object s, SelectionChangedEventArgs e)
    {
        if (!refreshing && ModesList.SelectedItem is ModeInfo m) await vm.SelectModeAsync(m.Mode);
    }
    Guid? SelectedTake() => TakesList.SelectedIndex is >= 0 and var i && i < vm.Takes.Count ? vm.Takes[i].Id : null;
    async void OnCopy(object s, RoutedEventArgs e) { if (SelectedTake() is { } id) await vm.CopyTakeAsync(id); }
    async void OnCopyRaw(object s, RoutedEventArgs e) { if (SelectedTake() is { } id) await vm.CopyTakeAsync(id, raw: true); }
    async void OnInsert(object s, RoutedEventArgs e) { if (SelectedTake() is { } id) await vm.InsertTakeAsync(id); }
}
