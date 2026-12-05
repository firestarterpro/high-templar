using System.Runtime.CompilerServices;
using HighTemplar.Engine;
using HighTemplar.Persistence;

namespace HighTemplar.Tests;

public sealed class FakeClock : IClock
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    public List<TimeSpan> Delays { get; } = [];
    public Task Delay(TimeSpan delay, CancellationToken ct) { ct.ThrowIfCancellationRequested(); Delays.Add(delay); UtcNow += delay; return Task.CompletedTask; }
    public void Advance(TimeSpan by) => UtcNow += by;
}

public static class Audio
{
    public const int Rate = 16000;
    public static AudioFrame Voiced() => new(Enumerable.Repeat((short)3000, 1600).ToArray(), Rate);
    public static AudioFrame Quiet() => new(Enumerable.Repeat((short)10, 1600).ToArray(), Rate);
    public static IEnumerable<AudioFrame> Voiced(int frames) => Enumerable.Range(0, frames).Select(_ => Voiced());
    public static IEnumerable<AudioFrame> Quiet(int frames) => Enumerable.Range(0, frames).Select(_ => Quiet());
    public static IEnumerable<AudioFrame> Startup() => Quiet(4); // 400 ms excluded
    public static int VoicedSamples(IEnumerable<SpeechSegment> segments) => segments.Sum(s => s.Samples.Count(x => x == 3000));
    public static int VoicedSamples(IEnumerable<AudioFrame> frames) => frames.Sum(f => f.Samples.Count(x => x == 3000));
}

/// <summary>Scripted live microphone: yields the script, then waits like an open mic until cancelled.</summary>
public sealed class ScriptedAudio(IEnumerable<AudioFrame> script, Action? onFrame = null, bool endsItself = false) : IAudioSource, IAudioCapture
{
    readonly List<AudioFrame> frames = script.ToList();
    public int Delivered { get; private set; }
    public bool Disposed { get; private set; }
    public TaskCompletionSource AllDelivered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Exception? OpenFails { get; set; }
    public int SampleRate => Audio.Rate;
    public Task<IAudioCapture> OpenAsync(string inputDevice, CancellationToken ct) =>
        OpenFails is null ? Task.FromResult<IAudioCapture>(this) : Task.FromException<IAudioCapture>(OpenFails);
    public async IAsyncEnumerable<AudioFrame> FramesAsync([EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var f in frames)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
            Delivered++;
            onFrame?.Invoke();
            yield return f;
        }
        AllDelivered.TrySetResult();
        if (!endsItself) await Task.Delay(Timeout.Infinite, ct);
    }
    public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
}

public sealed class FakeStt : ITranscriptionProvider
{
    public Queue<Func<CancellationToken, Task<string>>> Script { get; } = new();
    public Func<CancellationToken, Task<string>> Default { get; set; } = _ => Task.FromResult("hello world");
    public int Calls { get; private set; }
    public ProviderId Id => ProviderId.Groq;
    public Task<string> TranscribeAsync(TranscriptionRequest request, CancellationToken ct)
    {
        Calls++;
        return (Script.Count > 0 ? Script.Dequeue() : Default)(ct);
    }
}

public sealed class FakeTransform(MemoryStore store) : ITransformProvider
{
    public Func<string, DictationMode, Task<string>> Behavior { get; set; } = (raw, _) => Task.FromResult(char.ToUpper(raw[0]) + raw[1..] + ".");
    public int Calls { get; private set; }
    public int StoredWhenCalled { get; private set; } = -1;
    public string? LastRaw { get; private set; }
    public DictationMode? LastMode { get; private set; }
    public ContextPack? LastContext { get; private set; }
    public ProviderId Id => ProviderId.Groq;
    public Task<string> TransformAsync(string raw, DictationMode mode, IReadOnlyList<string> hints, ContextPack? context, CancellationToken ct)
    {
        Calls++;
        (LastRaw, LastMode, LastContext) = (raw, mode, context);
        StoredWhenCalled = store.Items.Count;
        return Behavior(raw, mode);
    }
}

public sealed class MemoryStore : ITranscriptStore
{
    public List<Transcript> Items { get; } = [];
    public int FailSavesFrom { get; set; } = int.MaxValue; // 1-based save index to start failing at
    public int Saves { get; private set; }
    public Task SaveAsync(Transcript t, CancellationToken ct)
    {
        if (++Saves >= FailSavesFrom) throw new IOException("disk full");
        int i = Items.FindIndex(x => x.Id == t.Id);
        if (i >= 0) Items[i] = t; else Items.Add(t);
        return Task.CompletedTask;
    }
    public Task<Transcript?> GetAsync(Guid id, CancellationToken ct) => Task.FromResult(Items.FirstOrDefault(x => x.Id == id));
    public Task<IReadOnlyList<Transcript>> RecentAsync(int count, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Transcript>>(Items.OrderByDescending(x => x.Captured).Take(count).ToList());
}

public sealed class FakeTargets : ITargetService
{
    public TargetInfo Captured { get; set; } = new() { WindowHandle = 100, ProcessId = 7, ProcessName = "notepad", AppLabel = "Notepad", Class = TargetClass.PlainEditor, ControlKey = "edit1" };
    public Func<TargetInfo, TargetInfo> Observe { get; set; } = c => c;
    public Task<TargetInfo> CaptureAsync(CancellationToken ct) => Task.FromResult(Captured);
    public Task<TargetInfo> ObserveAsync(TargetInfo captured, CancellationToken ct) => Task.FromResult(Observe(captured));
}

public sealed class FakeInsertion : IInsertionService
{
    public InsertionResult Result { get; set; } = new(InsertionOutcome.Confirmed, ReasonCode.None, InsertionStrategy.ClipboardPaste);
    public Exception? Throws { get; set; }
    public List<InsertionRequest> Inserted { get; } = [];
    public List<string> Copied { get; } = [];
    public Task<InsertionResult> InsertAsync(InsertionRequest request, CancellationToken ct)
    {
        Inserted.Add(request);
        return Throws is null ? Task.FromResult(Result) : Task.FromException<InsertionResult>(Throws);
    }
    public Task<InsertionResult> CopyAsync(string text, CancellationToken ct)
    {
        Copied.Add(text);
        return Task.FromResult(new InsertionResult(InsertionOutcome.CopiedOnly, ReasonCode.CopiedOnly, InsertionStrategy.CopyOnly));
    }
}

public sealed class FakeOffline : IOfflineTranscriber
{
    public bool IsAvailable { get; set; } = true;
    public string Text { get; set; } = "offline words";
    public int Calls { get; private set; }
    public ProviderId Id => ProviderId.OfflineWhisper;
    public Task<string> TranscribeAsync(TranscriptionRequest request, CancellationToken ct) { Calls++; return Task.FromResult(Text); }
}

public sealed class MutableGlossary : IGlossarySource { public Glossary Current { get; set; } = Glossary.Empty; }

public sealed class FakeClipboard(string? text) : IClipboardReader
{
    public string? Text { get; set; } = text;
    public int Reads { get; private set; }
    public Task<string?> ReadTextAsync(CancellationToken ct) { Reads++; return Task.FromResult(Text); }
}

public sealed class RecordingDiagnostics : IDiagnostics
{
    public List<DiagnosticEvent> Events { get; } = [];
    public void Record(DiagnosticEvent e) { lock (Events) Events.Add(e); }
}

/// <summary>Reversible stand-in for DPAPI so tests never touch real protected state or Windows.</summary>
public sealed class XorProtector(byte key = 0x5A) : IBlobProtector
{
    public byte[] Protect(byte[] data) => data.Select(b => (byte)(b ^ key)).ToArray();
    public byte[] Unprotect(byte[] data) => data.Select(b => (byte)(b ^ key)).ToArray();
}

public sealed record Scenario(IEnumerable<AudioFrame> Frames, Action<Rig> Configure);

public sealed class Rig
{
    public FakeClock Clock { get; } = new();
    public MemoryStore Store { get; } = new();
    public FakeStt Stt { get; } = new();
    public FakeTransform Transform { get; }
    public FakeTargets Targets { get; } = new();
    public FakeInsertion Insertion { get; } = new();
    public RecordingDiagnostics Diagnostics { get; } = new();
    public StaticSettings Settings { get; } = new(new DictationSettings { Mode = DictationMode.CopilotChat, AutoMode = false });
    public UsageMeter Meter { get; }
    public MutableGlossary Glossary { get; } = new();
    public FakeClipboard Clipboard { get; } = new(null);
    public FakeOffline Offline { get; } = new();
    public bool UseOffline { get; set; }
    public ModePipeline Pipeline { get; private set; } = null!;
    public RetryPolicy Retry { get; }
    public ScriptedAudio Mic { get; }
    public InsertionTransactionLog TransactionLog { get; } = new();
    public DictationCoordinator Coordinator { get; }

    public Rig(Scenario s) : this(s.Frames, s.Configure) { }

    public Rig(IEnumerable<AudioFrame> script, Action<Rig>? configure = null, bool endsItself = false, Func<Rig, Action?>? onFrame = null)
    {
        Transform = new FakeTransform(Store);
        Retry = new RetryPolicy(Clock);
        Meter = new UsageMeter(Clock);
        configure?.Invoke(this);
        Mic = new ScriptedAudio(script, onFrame?.Invoke(this), endsItself);
        Pipeline = new ModePipeline(Transform, Retry, Glossary, Meter, Clock, Clipboard);
        Coordinator = new DictationCoordinator(Mic, Stt, Pipeline, Store, Targets, Insertion, Settings, new DefaultModeResolver(), Diagnostics, Clock, Retry,
            Meter, UseOffline ? Offline : null) { TransactionLog = TransactionLog };
    }

    public static Scenario OneUtterance(Action<Rig> configure) => new(OneUtterance(), configure);

    public static IEnumerable<AudioFrame> OneUtterance() => Audio.Startup().Concat(Audio.Voiced(10)).Concat(Audio.Quiet(20));
}
