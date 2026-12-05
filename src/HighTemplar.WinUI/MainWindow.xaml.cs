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
    int mirrorQueued;
    // The take list as last shown, with the id behind every row. Clicks resolve against this, never against the live collection.
    TakeListSnapshot shown = TakeListSnapshot.Empty;

    public MainWindow(CommandCenterViewModel viewModel)
    {
        vm = viewModel;
        InitializeComponent();
        vm.PropertyChanged += (_, _) => RequestMirror();
        vm.Usage.PropertyChanged += (_, _) => RequestMirror();
        vm.Hud.PropertyChanged += (_, _) => RequestMirror();
        vm.Modes.CollectionChanged += (_, _) => RequestMirror();
        vm.Takes.CollectionChanged += (_, _) => RequestMirror();
    }

    /// <summary>Many change events in a row (a refresh adds rows one by one) cost one rebuild.</summary>
    void RequestMirror()
    {
        if (Interlocked.Exchange(ref mirrorQueued, 1) == 1) return;
        if (!DispatcherQueue.TryEnqueue(Mirror)) Interlocked.Exchange(ref mirrorQueued, 0);
    }

    void Mirror()
    {
        Interlocked.Exchange(ref mirrorQueued, 0);
        refreshing = true;
        var selected = SelectedTake();
        StatusText.Text = vm.Status;
        StateText.Text = vm.Hud.State == DictationState.Idle && !vm.Hud.ShowsNotice ? "Ready" : vm.Hud.Label;
        var modes = vm.Modes.ToList();
        ModesList.ItemsSource = modes;
        ModesList.SelectedItem = modes.FirstOrDefault(m => m.IsCurrent);
        shown = TakeListSnapshot.From(vm.Takes.ToList());
        TakesList.ItemsSource = shown.Rows;
        if (selected is { } id && shown.IndexOf(id) is >= 0 and var row) TakesList.SelectedIndex = row; // keep the user's selection across a refresh
        UsageSummary.Text = vm.Usage.Summary;
        AudioBar.Value = vm.Usage.AudioPercent;
        TokenBar.Value = vm.Usage.TextTokenPercent;
        refreshing = false;
    }

    Action<bool>? setCopy, setHud;

    /// <summary>Connects the two option switches to stored settings. Initial values are shown without firing the change handlers.</summary>
    public void BindOptions(bool copy, bool hud, Action<bool> onCopy, Action<bool> onHud)
    {
        refreshing = true; CopySwitch.IsOn = copy; HudSwitch.IsOn = hud; refreshing = false;
        setCopy = onCopy; setHud = onHud;
    }
    void OnCopySwitch(object s, RoutedEventArgs e) { if (!refreshing) setCopy?.Invoke(CopySwitch.IsOn); }
    void OnHudSwitch(object s, RoutedEventArgs e) { if (!refreshing) setHud?.Invoke(HudSwitch.IsOn); }

    async void OnToggle(object s, RoutedEventArgs e) => await vm.ToggleAsync();
    async void OnCancel(object s, RoutedEventArgs e) => await vm.CancelAsync();
    async void OnModeSelected(object s, SelectionChangedEventArgs e)
    {
        if (!refreshing && ModesList.SelectedItem is ModeInfo m) await vm.SelectModeAsync(m.Mode);
    }
    Guid? SelectedTake() => shown.IdAt(TakesList.SelectedIndex);
    async void OnCopy(object s, RoutedEventArgs e) { if (SelectedTake() is { } id) await vm.CopyTakeAsync(id); }
    async void OnCopyRaw(object s, RoutedEventArgs e) { if (SelectedTake() is { } id) await vm.CopyTakeAsync(id, raw: true); }
    async void OnInsert(object s, RoutedEventArgs e) { if (SelectedTake() is { } id) await vm.InsertTakeAsync(id); }
}
