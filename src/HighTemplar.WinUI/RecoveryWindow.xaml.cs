using HighTemplar.ViewModels;
using Microsoft.UI.Xaml;

namespace HighTemplar.WinUI;

/// <summary>Transcript recovery. Lists takes whose insertion is not confirmed; logic is in <see cref="RecoveryViewModel"/>.</summary>
public sealed partial class RecoveryWindow : Window
{
    readonly RecoveryViewModel vm;

    public RecoveryWindow(RecoveryViewModel viewModel)
    {
        vm = viewModel;
        InitializeComponent();
        vm.PropertyChanged += (_, _) => DispatcherQueue.TryEnqueue(Mirror);
        vm.Attempts.CollectionChanged += (_, _) => DispatcherQueue.TryEnqueue(Mirror);
        vm.Items.CollectionChanged += (_, _) => DispatcherQueue.TryEnqueue(Mirror);
    }

    public async Task ReloadAsync() => await vm.RefreshAsync();

    void Mirror()
    {
        MessageText.Text = vm.Message;
        ItemsList.ItemsSource = vm.Items.Select(i => $"{i.Captured.LocalDateTime:t}  {i.Mode}  {i.Explanation}").ToList();
        AttemptsList.ItemsSource = vm.Attempts.Select(a => $"{a.Explanation}: {a.Preview}").ToList();
    }

    async void OnCopyAttempt(object s, RoutedEventArgs e) { if (AttemptsList.SelectedIndex >= 0) await vm.CopyAttemptAsync(AttemptsList.SelectedIndex); }

    Guid? Selected() => ItemsList.SelectedIndex is >= 0 and var i && i < vm.Items.Count ? vm.Items[i].Id : null;
    async void OnCopy(object s, RoutedEventArgs e) { if (Selected() is { } id) await vm.CopyAsync(id); }
    async void OnCopyRaw(object s, RoutedEventArgs e) { if (Selected() is { } id) await vm.CopyAsync(id, raw: true); }
    async void OnInsert(object s, RoutedEventArgs e) { if (Selected() is { } id) await vm.InsertAsync(id); }
    async void OnRefresh(object s, RoutedEventArgs e) => await vm.RefreshAsync();
}
