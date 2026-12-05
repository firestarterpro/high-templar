using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace HighTemplar.WinUI.Controls;

/// <summary>A usage bar: violet-to-cyan normally, amber from 80 percent, crimson at the cap. The number is always printed.</summary>
public sealed partial class Meter : UserControl
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(Meter), new PropertyMetadata("", (d, _) => ((Meter)d).Apply()));
    public static readonly DependencyProperty PercentProperty = DependencyProperty.Register(nameof(Percent), typeof(double), typeof(Meter), new PropertyMetadata(0.0, (d, _) => ((Meter)d).Apply()));

    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public double Percent { get => (double)GetValue(PercentProperty); set => SetValue(PercentProperty, value); }

    public Meter() { InitializeComponent(); Loaded += (_, _) => Apply(); }

    void OnSize(object s, SizeChangedEventArgs e) => Apply();

    void Apply()
    {
        if (Fill is null) return;
        double p = Math.Clamp(double.IsNaN(Percent) ? 0 : Percent, 0, 100);
        Caption.Text = Label.ToUpperInvariant();
        Value.Text = $"{p:0}%";
        Value.Foreground = Psionic.Brush(p >= 100 ? "HtCrimson" : p >= 80 ? "HtAmber" : "HtDim");
        Fill.Background = p >= 100 ? Psionic.Brush("HtCrimson") : p >= 80 ? Psionic.Brush("HtAmber") : Psionic.Brush("HtCrystal");
        Fill.Width = Track.ActualWidth * p / 100.0;
        AutomationProperties.SetName(this, $"{Label} {p:0} percent of today's cap");
    }
}
