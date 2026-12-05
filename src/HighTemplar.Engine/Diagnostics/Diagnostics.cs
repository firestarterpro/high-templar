using System.Text.Json;
using System.Text.Json.Serialization;

namespace HighTemplar.Engine;

/// <summary>
/// Privacy contract: diagnostic events never carry transcript text, audio, keys or clipboard contents.
/// Only enums, numbers, ids, timestamps and short identifiers (provider / process names) are allowed.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "event")]
[JsonDerivedType(typeof(StateChangedEvent), "state")]
[JsonDerivedType(typeof(TargetCapturedEvent), "target")]
[JsonDerivedType(typeof(StrategySelectedEvent), "strategy")]
[JsonDerivedType(typeof(ProviderCallEvent), "provider")]
[JsonDerivedType(typeof(TransformResultEvent), "transform")]
[JsonDerivedType(typeof(InsertionResultEvent), "insertion")]
[JsonDerivedType(typeof(ClipboardResultEvent), "clipboard")]
[JsonDerivedType(typeof(CommandCorrelationEvent), "command")]
[JsonDerivedType(typeof(TakeFailedEvent), "failure")]
public abstract record DiagnosticEvent(Guid TakeId, DateTimeOffset At);

public sealed record StateChangedEvent(Guid TakeId, DateTimeOffset At, DictationState From, DictationState To, ReasonCode Reason) : DiagnosticEvent(TakeId, At);
public sealed record TargetCapturedEvent(Guid TakeId, DateTimeOffset At, string ProcessName, string CapabilityClass) : DiagnosticEvent(TakeId, At);
public sealed record StrategySelectedEvent(Guid TakeId, DateTimeOffset At, InsertionStrategy Strategy, string ProfileId, ReasonCode Reason) : DiagnosticEvent(TakeId, At);
public sealed record ProviderCallEvent(Guid TakeId, DateTimeOffset At, string Provider, string Operation, int Attempts, bool Success, ReasonCode Reason) : DiagnosticEvent(TakeId, At);
public sealed record TransformResultEvent(Guid TakeId, DateTimeOffset At, TransformCategory Category, DictationMode Mode) : DiagnosticEvent(TakeId, At);
public sealed record InsertionResultEvent(Guid TakeId, DateTimeOffset At, InsertionStatus Status, InsertionStrategy Strategy, ReasonCode Reason) : DiagnosticEvent(TakeId, At);
public sealed record ClipboardResultEvent(Guid TakeId, DateTimeOffset At, ClipboardPolicy Policy, bool Restored, ReasonCode Reason) : DiagnosticEvent(TakeId, At);
public sealed record CommandCorrelationEvent(Guid TakeId, DateTimeOffset At, string CommandId) : DiagnosticEvent(TakeId, At);
public sealed record TakeFailedEvent(Guid TakeId, DateTimeOffset At, ReasonCode Reason, long DurationMs) : DiagnosticEvent(TakeId, At);

public interface IDiagnostics { void Record(DiagnosticEvent e); }

public sealed class NullDiagnostics : IDiagnostics { public void Record(DiagnosticEvent e) { } }

public sealed class MemoryDiagnostics : IDiagnostics
{
    readonly List<DiagnosticEvent> _events = [];
    public IReadOnlyList<DiagnosticEvent> Events { get { lock (_events) return _events.ToList(); } }
    public void Record(DiagnosticEvent e) { lock (_events) _events.Add(e); }
}

public static class DiagnosticsJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = false
    };
    public static string Serialize(DiagnosticEvent e) => JsonSerializer.Serialize(e, Options);
}
