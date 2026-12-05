using HighTemplar.ViewModels;
using HighTemplar.Windows;
using Microsoft.UI.Windowing;
using WinRT.Interop;

namespace HighTemplar.WinUI;

/// <summary>Passive Storm HUD: state only, never takes focus, hidden from Alt+Tab, always on top, no title bar.</summary>
public sealed partial class HudWindow : Microsoft.UI.Xaml.Window
{
    const int HudWidth = 260, LabelHeight = 48, DetailHeight = 120;
    readonly HudViewModel vm;
    int placedHeight; // 0 until the first show

    public HudWindow(HudViewModel viewModel)
    {
        vm = viewModel;
        InitializeComponent();
        nint hwnd = WindowNative.GetWindowHandle(this);
        HudWindowStyle.Apply(hwnd);
        if (AppWindow.Presenter is OverlappedPresenter p) { p.IsAlwaysOnTop = true; p.IsResizable = false; p.SetBorderAndTitleBar(false, false); }
        AppWindow.Resize(new(HudWidth, LabelHeight));
        vm.PropertyChanged += (_, _) => DispatcherQueue.TryEnqueue(Apply);
    }

    void Apply()
    {
        LabelText.Text = vm.Label;
        // The reason behind "Needs attention" (a refused start, a held take) is shown under the headline, so a failure is never just a colour.
        DetailText.Text = vm.Detail;
        DetailText.Visibility = vm.Detail.Length > 0 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        if (vm.IsVisible) { Place(); AppWindow.Show(false); } // Show(false) does not activate the window
        else AppWindow.Hide();
    }

    /// <summary>
    /// Sizes the window for what it shows and, on the first show and whenever the size changes, puts it inside the primary display's
    /// work area (the OS default placement of a never-activated window is not guaranteed to be on screen).
    /// </summary>
    void Place()
    {
        int height = vm.Detail.Length > 0 ? DetailHeight : LabelHeight;
        if (height == placedHeight) return;
        placedHeight = height;
        AppWindow.Resize(new(HudWidth, height));
        var area = DisplayArea.Primary.WorkArea;
        var (x, y) = HudPlacement.Compute(area.X, area.Y, area.Width, area.Height, HudWidth, height);
        AppWindow.Move(new(x, y));
    }
}
