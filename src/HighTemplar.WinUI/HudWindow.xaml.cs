using HighTemplar.Engine;
using HighTemplar.ViewModels;
using HighTemplar.Windows;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using WinRT.Interop;

namespace HighTemplar.WinUI;

/// <summary>Passive Storm HUD: state only, never takes focus, hidden from Alt+Tab, always on top, no title bar.</summary>
public sealed partial class HudWindow : Window
{
    const int HudWidth = 320, LabelHeight = 52, DetailHeight = 112;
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

    /// <summary>The floating pop-up is off unless the owner turns it on (the status shows in the main window instead).</summary>
    public Func<bool> Enabled { get; set; } = () => false;
    public void Refresh() => DispatcherQueue.TryEnqueue(Apply);

    void Apply()
    {
        bool attention = vm.Detail.Length > 0 && vm.State is DictationState.Idle or DictationState.Completed or DictationState.Failed;
        Orb.SetState(vm.State, attention);
        PillBorder.BorderBrush = StateBrush(vm.State, attention);
        LabelText.Text = vm.Label;
        DetailText.Text = vm.Detail;
        DetailText.Visibility = vm.Detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (vm.IsVisible && Enabled()) { Place(); AppWindow.Show(false); } // Show(false) does not activate the window
        else AppWindow.Hide();
    }

    Brush StateBrush(DictationState state, bool attention)
    {
        string key = (attention || state == DictationState.Failed) ? "StateAttentionBrush" : state switch
        {
            DictationState.Arming or DictationState.Listening or DictationState.Segmenting => "StateListeningBrush",
            DictationState.Transcribing or DictationState.Transforming or DictationState.Inserting => "StateProcessingBrush",
            DictationState.Completed => "StateConfirmedBrush",
            _ => "PsionicHairlineBrush"
        };
        return (Brush)Microsoft.UI.Xaml.Application.Current.Resources[key];
    }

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
