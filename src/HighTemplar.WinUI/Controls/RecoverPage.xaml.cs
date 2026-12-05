using HighTemplar.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace HighTemplar.WinUI.Controls;

public sealed record RecoverTakeRow(Guid Id, string TimeLabel, string ModeLabel, string Explanation);
public sealed record RecoverAttemptRow(string Explanation, string Preview, Visibility ProtectedVisibility);

public sealed partial class RecoverPage : UserControl
{
    RecoveryViewModel? vm;

    public RecoverPage() => InitializeComponent();

    public void Bind(RecoveryViewModel viewModel)
    {
        if (vm is not null) return;
        vm = viewModel;
        vm.PropertyChanged += (_, _) => DispatcherQueue.TryEnqueue(Mirror);
        vm.Attempts.CollectionChanged += (_, _) => DispatcherQueue.TryEnqueue(Mirror);
        vm.Items.CollectionChanged += (_, _) => DispatcherQueue.TryEnqueue(Mirror);
        Mirror();
    }

    public async Task ReloadAsync() { if (vm is not null) await vm.RefreshAsync(); }

    void Mirror()
    {
        if (vm is null) return;
        MessageText.Text = vm.Message;
        ItemsList.ItemsSource = vm.Items.Select(i => new RecoverTakeRow(i.Id, i.Captured.LocalDateTime.ToString("t"), i.Mode.ToString(), i.Explanation)).ToList();
        AttemptsList.ItemsSource = vm.Attempts.Select(a => new RecoverAttemptRow(
            a.Explanation,
            a.IsProtected ? "•••" : a.Preview,
            a.IsProtected ? Visibility.Visible : Visibility.Collapsed)).ToList();
    }

    async void OnCopyAttempt(object s, RoutedEventArgs e) { if (vm is not null && AttemptsList.SelectedIndex >= 0) await vm.CopyAttemptAsync(AttemptsList.SelectedIndex); }
    Guid? Selected() => ItemsList.SelectedItem is RecoverTakeRow r ? r.Id : null;
    async void OnCopy(object s, RoutedEventArgs e) { if (vm is not null && Selected() is { } id) await vm.CopyAsync(id); }
    async void OnCopyRaw(object s, RoutedEventArgs e) { if (vm is not null && Selected() is { } id) await vm.CopyAsync(id, raw: true); }
    async void OnInsert(object s, RoutedEventArgs e) { if (vm is not null && Selected() is { } id) await vm.InsertAsync(id); }
    async void OnRefresh(object s, RoutedEventArgs e) { if (vm is not null) await vm.RefreshAsync(); }
}
