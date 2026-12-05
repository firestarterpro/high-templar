using HighTemplar.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace HighTemplar.WinUI;

/// <summary>What the orb (HUD, header) shows. Each kind has its own geometry, so state is never colour alone.</summary>
public enum OrbKind { Idle, Listening, Processing, Done, Attention }

public enum PillTone { Neutral, Violet, Cyan, Amber, Emerald, Crimson }

/// <summary>Presentation helpers shared by every surface: token lookup, state-to-look mapping, motion policy.</summary>
public static class Psionic
{
    public static Brush Brush(string key) => (Brush)Microsoft.UI.Xaml.Application.Current.Resources[key];

    public static OrbKind KindOf(DictationState state, bool attention) =>
        attention ? OrbKind.Attention : state switch
        {
            DictationState.Arming or DictationState.Listening or DictationState.Segmenting => OrbKind.Listening,
            DictationState.Transcribing or DictationState.Transforming or DictationState.Inserting => OrbKind.Processing,
            DictationState.Completed => OrbKind.Done,
            DictationState.Failed => OrbKind.Attention,
            _ => OrbKind.Idle
        };

    /// <summary>Windows "Show animations" setting. Read each time so a change takes effect without a restart.</summary>
    public static bool MotionEnabled
    {
        get { try { return new UISettings().AnimationsEnabled; } catch (Exception) { return true; } }
    }

    public static (string Text, PillTone Tone) Outcome(InsertionOutcome o) => o switch
    {
        InsertionOutcome.Confirmed => ("CONFIRMED", PillTone.Emerald),
        InsertionOutcome.Unconfirmed => ("UNCONFIRMED", PillTone.Amber),
        InsertionOutcome.Refused => ("REFUSED", PillTone.Crimson),
        InsertionOutcome.Failed => ("FAILED", PillTone.Crimson),
        InsertionOutcome.CopiedOnly => ("COPIED", PillTone.Cyan),
        InsertionOutcome.Held => ("HELD", PillTone.Amber),
        _ => ("NOT INSERTED", PillTone.Neutral)
    };

    public static string PathText(ModePath p) => p switch
    {
        ModePath.NoCall => "no rewrite",
        ModePath.RulesOnly => "rules only",
        ModePath.RulesFirst => "rules first, AI if needed",
        _ => "AI rewrite"
    };

    public static string StateTitle(DictationState s, bool attention) => attention ? "Needs attention" : s switch
    {
        DictationState.Arming => "Getting ready",
        DictationState.Listening or DictationState.Segmenting => "Listening",
        DictationState.Transcribing => "Transcribing",
        DictationState.Transforming => "Rewriting",
        DictationState.Inserting => "Inserting",
        DictationState.Completed => "Done",
        DictationState.Failed => "Needs attention",
        _ => "Ready"
    };

    public static string KindBrushKey(OrbKind k) => k switch
    {
        OrbKind.Listening => "HtCyan",
        OrbKind.Processing => "HtAmber",
        OrbKind.Done => "HtEmerald",
        OrbKind.Attention => "HtCrimson",
        _ => "HtViolet"
    };
}
