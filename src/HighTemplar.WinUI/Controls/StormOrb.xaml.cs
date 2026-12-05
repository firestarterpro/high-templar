using HighTemplar.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace HighTemplar.WinUI.Controls;

public sealed partial class StormOrb : UserControl
{
    readonly UISettings uiSettings = new();
    Storyboard? activeStory;
    DictationState currentState = DictationState.Idle;
    bool currentAttention;

    public StormOrb() => InitializeComponent();

    public void SetState(DictationState state, bool attention)
    {
        if (state == currentState && attention == currentAttention) return;
        currentState = state;
        currentAttention = attention;

        StopMotion();
        IdleShape.Visibility = Visibility.Collapsed;
        ListeningGroup.Visibility = Visibility.Collapsed;
        ProcessingGroup.Visibility = Visibility.Collapsed;
        ConfirmedShape.Visibility = Visibility.Collapsed;
        AttentionGroup.Visibility = Visibility.Collapsed;

        if (attention || state == DictationState.Failed)
        {
            AttentionGroup.Visibility = Visibility.Visible;
            return;
        }

        switch (state)
        {
            case DictationState.Arming or DictationState.Listening or DictationState.Segmenting:
                ListeningGroup.Visibility = Visibility.Visible;
                if (uiSettings.AnimationsEnabled) StartBreathe();
                break;
            case DictationState.Transcribing or DictationState.Transforming or DictationState.Inserting:
                ProcessingGroup.Visibility = Visibility.Visible;
                if (uiSettings.AnimationsEnabled) StartSpin();
                break;
            case DictationState.Completed:
                ConfirmedShape.Visibility = Visibility.Visible;
                break;
            default:
                IdleShape.Visibility = Visibility.Visible;
                break;
        }
    }

    void StartBreathe()
    {
        var sb = new Storyboard { RepeatBehavior = RepeatBehavior.Forever, AutoReverse = true };
        var ax = new DoubleAnimation { From = 0.92, To = 1.12, Duration = TimeSpan.FromMilliseconds(900) };
        var ay = new DoubleAnimation { From = 0.92, To = 1.12, Duration = TimeSpan.FromMilliseconds(900) };
        Storyboard.SetTarget(ax, ListeningScale); Storyboard.SetTargetProperty(ax, "ScaleX");
        Storyboard.SetTarget(ay, ListeningScale); Storyboard.SetTargetProperty(ay, "ScaleY");
        sb.Children.Add(ax); sb.Children.Add(ay);
        activeStory = sb;
        sb.Begin();
    }

    void StartSpin()
    {
        var sb = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        var rot = new DoubleAnimation { From = 0, To = 360, Duration = TimeSpan.FromMilliseconds(1100) };
        Storyboard.SetTarget(rot, ProcessingRotate); Storyboard.SetTargetProperty(rot, "Angle");
        sb.Children.Add(rot);
        activeStory = sb;
        sb.Begin();
    }

    void StopMotion()
    {
        activeStory?.Stop();
        activeStory = null;
        ListeningScale.ScaleX = 1; ListeningScale.ScaleY = 1;
        ProcessingRotate.Angle = 0;
    }
}
