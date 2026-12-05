using System.Collections.ObjectModel;
using HighTemplar.Engine;

namespace HighTemplar.ViewModels;

public interface IDiagnosticsSource
{
    string Folder { get; }
    IReadOnlyList<DiagnosticEvent> Recent(int max);
}

public sealed record DiagnosticRow(DateTimeOffset Time, string Kind, string Detail, bool IsProblem);

/// <summary>
/// Diagnostics view: a privacy-safe timeline (the events carry identifiers, enums and counts only, never text, audio or app names)
/// with a plain-language reason for anything that went wrong.
/// </summary>
public sealed class DiagnosticsViewModel(IDiagnosticsSource source) : ObservableBase
{
    public ObservableCollection<DiagnosticRow> Rows { get; } = [];
    string summary = "";
    public string Summary { get => summary; private set => Set(ref summary, value); }
    public string Folder => source.Folder;

    public static string Describe(DiagnosticEvent e)
    {
        string reason = e.Reason != ReasonCode.None ? $" ({e.Reason})" : "";
        return e.Kind switch
        {
            DiagnosticKind.StateChanged => $"{e.FromState} to {e.ToState}{reason}",
            DiagnosticKind.SessionStarted => $"Started, {e.Style}",
            DiagnosticKind.SessionEnded => $"Ended{reason}, {e.DurationMs} ms",
            DiagnosticKind.TranscriptionResult => $"Transcription by {e.Provider}{(e.UsedFallback ? " (offline fallback)" : "")}, {e.RetryCount} retries{reason}",
            DiagnosticKind.TransformResult => $"Rewrite {e.Transform} by {e.Provider}{(e.ClipboardUsed ? ", clipboard excerpt used" : "")}{reason}",
            DiagnosticKind.TargetCheck => $"Destination check: {(e.Reason == ReasonCode.None ? "unchanged" : TargetEvaluator.Explain(e.Reason))}",
            DiagnosticKind.InsertionResult => $"Insertion {e.Insertion} via {e.Strategy} into {e.TargetClass}{reason}",
            DiagnosticKind.ClipboardResult => $"Clipboard: {e.ClipboardReason}",
            DiagnosticKind.TakeCompleted => $"Take {e.Outcome}{reason}",
            DiagnosticKind.AudioLevel => $"Microphone: loudest {e.PeakPercent}%, average {e.RmsPercent}%, speech heard {e.VoicedMs} of {e.DurationMs} ms",
            _ => e.Kind.ToString()
        };
    }

    public static bool IsProblem(DiagnosticEvent e) =>
        e.Reason != ReasonCode.None && e.Kind != DiagnosticKind.ClipboardResult
        || e.Insertion is InsertionOutcome.Failed or InsertionOutcome.Refused or InsertionOutcome.Held
        || e.Transform == TransformOutcome.Failed
        || e.Outcome is TakeOutcome.Failed or TakeOutcome.Held;

    public void Refresh(int max = 200)
    {
        Rows.Clear();
        var events = source.Recent(max);
        foreach (var e in events) Rows.Add(new(e.Timestamp, e.Kind.ToString(), Describe(e), IsProblem(e)));
        int problems = Rows.Count(r => r.IsProblem);
        Summary = events.Count == 0 ? "No diagnostics recorded yet." : $"{events.Count} events, {problems} need attention.";
    }

    /// <summary>Only problem rows, for the "show problems" toggle.</summary>
    public IReadOnlyList<DiagnosticRow> Problems() => Rows.Where(r => r.IsProblem).ToList();
}

public sealed class DiagnosticsSourceAdapter(HighTemplar.Persistence.DiagnosticsReader reader) : IDiagnosticsSource
{
    public string Folder => reader.Directory;
    public IReadOnlyList<DiagnosticEvent> Recent(int max) => reader.Recent(max);
}
