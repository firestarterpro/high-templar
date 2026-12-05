using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HighTemplar.Engine;

namespace HighTemplar.Presentation;

public enum HudKind { Idle, Arming, Listening, Processing, Transformed, Inserted, Failed }

/// <summary>What the HUD shows. Deliberately has no transcript text member.</summary>
public sealed record HudModel(HudKind Kind, string Glyph, string Text)
{
    public string AutomationName => $"Storm HUD: {Text}";
}

public static class HudMapper
{
    public static HudModel Map(DictationState state, TakeResult? lastTake = null) => state switch
    {
        DictationState.Idle => Make(HudKind.Idle, "Idle"),
        DictationState.Arming => Make(HudKind.Arming, "Starting"),
        DictationState.Listening => Make(HudKind.Listening, "Listening"),
        DictationState.Segmenting or DictationState.Transcribing or DictationState.Transforming or DictationState.Inserting
            => Make(HudKind.Processing, "Working"),
        DictationState.Completed => Completed(lastTake),
        DictationState.Failed => Make(HudKind.Failed, ReasonText.Short(lastTake?.Reason ?? ReasonCode.None)),
        _ => Make(HudKind.Idle, "Idle")
    };

    static HudModel Completed(TakeResult? take) => take?.Outcome switch
    {
        TakeOutcome.Inserted => Make(HudKind.Inserted, "Inserted"),
        TakeOutcome.InsertionUnconfirmed => Make(HudKind.Transformed, "Sent, not confirmed"),
        TakeOutcome.CopiedOnly => Make(HudKind.Transformed, "Copied"),
        TakeOutcome.Held => Make(HudKind.Transformed, "Ready to review"),
        TakeOutcome.Failed => Make(HudKind.Failed, ReasonText.Short(take.Reason)),
        TakeOutcome.NothingToInsert or TakeOutcome.Cancelled => Make(HudKind.Idle, "Idle"),
        _ => Make(HudKind.Transformed, "Done")
    };

    public static string GlyphFor(HudKind k) => k switch
    {
        HudKind.Idle => "○",        // ○
        HudKind.Arming => "◐",      // ◐
        HudKind.Listening => "●",   // ●
        HudKind.Processing => "…",  // …
        HudKind.Transformed => "✎", // ✎
        HudKind.Inserted => "✓",    // ✓
        _ => "✕"                    // ✕
    };

    static HudModel Make(HudKind k, string text) => new(k, GlyphFor(k), text);
}

public sealed partial class HudViewModel : ObservableObject
{
    readonly IUiThread ui;
    TakeResult? lastTake;

    /// <summary>Completed and failed states fade out after this long (the view runs the timer).</summary>
    public TimeSpan AutoHideAfter { get; } = TimeSpan.FromSeconds(4);

    [ObservableProperty] HudModel model = HudMapper.Map(DictationState.Idle);
    [ObservableProperty] bool isVisible;
    bool dismissed;

    public event Action<bool>? VisibilityChanged;

    public HudViewModel(IDictationActions dictation, IUiThread ui)
    {
        this.ui = ui;
        dictation.TakeCompleted += t => ui.Post(() => { lastTake = t; });
        dictation.StateChanged += s => ui.Post(() => Apply(s));
        Apply(dictation.State);
    }

    public bool IsTransient => Model.Kind is HudKind.Transformed or HudKind.Inserted or HudKind.Failed;

    void Apply(DictationState state)
    {
        if (state is DictationState.Arming) { lastTake = null; }
        Model = HudMapper.Map(state, lastTake);
        dismissed = false;
        SetVisible(Model.Kind != HudKind.Idle);
    }

    void SetVisible(bool v)
    {
        if (IsVisible == v) return;
        IsVisible = v;
        VisibilityChanged?.Invoke(v);
    }

    [RelayCommand]
    public void Dismiss() { dismissed = true; SetVisible(false); }

    /// <summary>Called by the view's timer for transient states.</summary>
    public void AutoHide() { if (IsTransient && !dismissed) SetVisible(false); }
}
