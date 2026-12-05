using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace HighTemplar.WinUI.Controls;

/// <summary>Small status chip. The word is the signal; the tone only reinforces it.</summary>
public sealed partial class Pill : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(Pill), new PropertyMetadata("", (d, _) => ((Pill)d).Apply()));
    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(nameof(Tone), typeof(PillTone), typeof(Pill), new PropertyMetadata(PillTone.Neutral, (d, _) => ((Pill)d).Apply()));
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(nameof(Glyph), typeof(string), typeof(Pill), new PropertyMetadata("", (d, _) => ((Pill)d).Apply()));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public PillTone Tone { get => (PillTone)GetValue(ToneProperty); set => SetValue(ToneProperty, value); }
    public string Glyph { get => (string)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }

    public Pill() { InitializeComponent(); Loaded += (_, _) => Apply(); }

    void Apply()
    {
        if (Box is null) return;
        (string fg, string wash, string edge) = Tone switch
        {
            PillTone.Violet => ("HtViolet", "HtVioletWash", "HtViolet"),
            PillTone.Cyan => ("HtCyan", "HtCyanWash", "HtCyan"),
            PillTone.Amber => ("HtAmber", "HtAmberWash", "HtAmber"),
            PillTone.Emerald => ("HtEmerald", "HtEmeraldWash", "HtEmerald"),
            PillTone.Crimson => ("HtCrimson", "HtCrimsonWash", "HtCrimson"),
            _ => ("HtDim", "HtElevated", "HtHairline")
        };
        Label.Text = Text;
        Label.Foreground = Psionic.Brush(fg);
        Icon.Foreground = Psionic.Brush(fg);
        Box.Background = Psionic.Brush(wash);
        Box.BorderBrush = Psionic.Brush(edge);
        Icon.Glyph = Glyph;
        Icon.Visibility = Glyph.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(this, Text);
    }
}
