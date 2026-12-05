using HighTemplar.ViewModels;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace HighTemplar.WinUI;

/// <summary>Invocation Palette. Filtering and execution are in <see cref="PaletteViewModel"/> (unit tested).</summary>
public sealed partial class PaletteWindow : Microsoft.UI.Xaml.Window
{
    readonly PaletteViewModel vm;
    IReadOnlyList<PaletteItem> items = [];

    public PaletteWindow(PaletteViewModel viewModel)
    {
        vm = viewModel;
        InitializeComponent();
        AppWindow.Resize(new(520, 420));
        Reset();
    }

    /// <summary>Show fresh each time: empty query, first result selected.</summary>
    public void Reset()
    {
        QueryBox.Text = "";
        StatusText.Text = "";
        Refresh();
        QueryBox.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
    }

    void Refresh()
    {
        items = vm.Search(QueryBox.Text);
        Results.ItemsSource = items;
        if (items.Count > 0) Results.SelectedIndex = 0;
    }

    void OnQueryChanged(object s, TextChangedEventArgs e) => Refresh();

    async void OnQueryKeyDown(object s, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Escape: AppWindow.Hide(); break;
            case VirtualKey.Down when Results.SelectedIndex < items.Count - 1: Results.SelectedIndex++; break;
            case VirtualKey.Up when Results.SelectedIndex > 0: Results.SelectedIndex--; break;
            case VirtualKey.Enter when Results.SelectedItem is PaletteItem item: await Run(item); break;
        }
    }

    async void OnItemClick(object s, ItemClickEventArgs e) { if (e.ClickedItem is PaletteItem item) await Run(item); }

    async Task Run(PaletteItem item)
    {
        // Hide first so the previous app regains focus before any insertion action reads the destination.
        AppWindow.Hide();
        StatusText.Text = await vm.ExecuteAsync(item);
    }
}
