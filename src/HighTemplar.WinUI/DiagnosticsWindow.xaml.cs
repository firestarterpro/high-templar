using System.Diagnostics;
using HighTemplar.ViewModels;
using Microsoft.UI.Xaml;

namespace HighTemplar.WinUI;

/// <summary>Diagnostics timeline. The events hold identifiers and enums only, so nothing private is shown or exported from here.</summary>
public sealed partial class DiagnosticsWindow : Window
{
    readonly DiagnosticsViewModel vm;

    public DiagnosticsWindow(DiagnosticsViewModel viewModel) { vm = viewModel; InitializeComponent(); Reload(); }

    public void Reload()
    {
        vm.Refresh();
        SummaryText.Text = vm.Summary;
        var rows = ProblemsOnly.IsOn ? vm.Problems() : vm.Rows.ToList();
        RowsList.ItemsSource = rows.Select(r => $"{r.Time.LocalDateTime:T}  {(r.IsProblem ? "!" : " ")}  {r.Detail}").ToList();
    }

    void OnRefresh(object s, RoutedEventArgs e) => Reload();
    void OnToggle(object s, RoutedEventArgs e) => Reload();
    void OnOpenFolder(object s, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(vm.Folder); Process.Start(new ProcessStartInfo("explorer.exe", $"\"{vm.Folder}\"") { UseShellExecute = true }); } catch { }
    }
}
