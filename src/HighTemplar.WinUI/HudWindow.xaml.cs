using HighTemplar.ViewModels;
using HighTemplar.Windows;
using Microsoft.UI.Windowing;
using WinRT.Interop;

namespace HighTemplar.WinUI;

/// <summary>Passive Storm HUD: state only, never takes focus, hidden from Alt+Tab, always on top, no title bar.</summary>
public sealed partial class HudWindow : Microsoft.UI.Xaml.Window
{
    readonly HudViewModel vm;

    public HudWindow(HudViewModel viewModel)
    {
        vm = viewModel;
        InitializeComponent();
        nint hwnd = WindowNative.GetWindowHandle(this);
        HudWindowStyle.Apply(hwnd);
        if (AppWindow.Presenter is OverlappedPresenter p) { p.IsAlwaysOnTop = true; p.IsResizable = false; p.SetBorderAndTitleBar(false, false); }
        AppWindow.Resize(new(260, 48));
        vm.PropertyChanged += (_, _) => DispatcherQueue.TryEnqueue(Apply);
    }

    void Apply()
    {
        LabelText.Text = vm.Label;
        if (vm.IsVisible) AppWindow.Show(false); // Show(false) does not activate the window
        else AppWindow.Hide();
    }
}
