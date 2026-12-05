using System.Threading.Channels;
using HighTemplar.Engine;

namespace HighTemplar.Tests;

public sealed class FakeClock : IClock
{
    public long NowMs { get; set; } = 1_000;
    public DateTimeOffset UtcNow => new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero).AddMilliseconds(NowMs);
    public List<TimeSpan> Delays { get; } = [];
    public Task DelayAsync(TimeSpan delay, CancellationToken ct) { Delays.Add(delay); NowMs += (long)delay.TotalMilliseconds; return Task.CompletedTask; }
    public void Advance(int ms) => NowMs += ms;
}

public sealed class FakeAudio : IAudioCapture
{
    readonly Channel<AudioFrame> _channel = Channel.CreateUnbounded<AudioFrame>();
    public int SampleRate => 16000;
    public bool FailStart { get; set; }
    public int Started { get; private set; }
    long _t;
    public Task StartAsync(AudioCaptureOptions options, CancellationToken ct)
    {
        if (FailStart) throw new InvalidOperationException("no device");
        Started++;
        return Task.CompletedTask;
    }
    public IAsyncEnumerable<AudioFrame> ReadFramesAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
    public Task StopAsync() { _channel.Writer.TryComplete(); return Task.CompletedTask; }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    /// <summary>Push count frames of 100 ms each.</summary>
    public void Push(int count, bool speech)
    {
        for (int i = 0; i < count; i++)
        {
            _channel.Writer.TryWrite(new AudioFrame(_t, 100, speech, new byte[3200]));
            _t += 100;
        }
    }
}

public sealed class FakeTargets : ITargetTracker
{
    public TargetSnapshot Current { get; set; } = Targets.Notepad;
    public Task<TargetSnapshot> CaptureAsync(CancellationToken ct) => Task.FromResult(Current);
}

public static class Targets
{
    public static TargetSnapshot Notepad { get; } = new(100, 10, "notepad", "edit1", Capabilities: TargetCapabilities.AcceptsPaste);
}

public sealed class FakeInsertion : IInsertionService
{
    public List<InsertionRequest> Requests { get; } = [];
    public InsertionConfirmation Confirmation { get; set; } = InsertionConfirmation.Confirmed;
    public Task<InsertionResult> InsertAsync(InsertionRequest request, CancellationToken ct)
    {
        Requests.Add(request);
        return Task.FromResult(new InsertionResult(Confirmation, Confirmation == InsertionConfirmation.Failed ? ReasonCode.InsertionFailed : ReasonCode.None, "", request.Plan.Strategy));
    }
}

public sealed class FakeClipboard : IClipboardService
{
    public ClipboardSnapshot Current { get; set; } = new(ClipboardKind.Empty, null, 1);
    public List<string> Writes { get; } = [];
    public string? Restored { get; private set; }
    public Task<ClipboardSnapshot> CaptureAsync(CancellationToken ct) => Task.FromResult(Current);
    public Task<long> SetTextAsync(string text, bool excludeFromHistory, CancellationToken ct)
    {
        Writes.Add(text);
        Current = new(ClipboardKind.Text, text, Current.SequenceNumber + 1);
        return Task.FromResult(Current.SequenceNumber);
    }
    public Task<bool> RestoreTextAsync(string previousText, CancellationToken ct)
    {
        Restored = previousText;
        Current = new(ClipboardKind.Text, previousText, Current.SequenceNumber + 1);
        return Task.FromResult(true);
    }
    public Task<bool> ClearAsync(CancellationToken ct) { Current = new(ClipboardKind.Empty, null, Current.SequenceNumber + 1); return Task.FromResult(true); }
    public Task<long> GetSequenceNumberAsync(CancellationToken ct) => Task.FromResult(Current.SequenceNumber);
    /// <summary>Simulates another app writing to the clipboard.</summary>
    public void ExternalChange() => Current = Current with { SequenceNumber = Current.SequenceNumber + 1 };
}

public sealed class FakeStt(Func<int, string> text) : ITranscriptionProvider
{
    public int Calls { get; private set; }
    public Exception? Throw { get; set; }
    public string Name => "fake-stt";
    public Task<string> TranscribeAsync(TranscriptionRequest request, CancellationToken ct)
    {
        Calls++;
        if (Throw is not null) throw Throw;
        return Task.FromResult(text(Calls));
    }
}

public sealed class FakeTransform(Func<TransformRequest, int, string>? fn = null) : ITransformProvider
{
    public int Calls { get; private set; }
    public Func<TransformRequest, Task>? OnCall { get; set; }
    public Queue<Exception> Failures { get; } = new();
    public string Name => "fake-transform";
    public async Task<string> TransformAsync(TransformRequest request, CancellationToken ct)
    {
        Calls++;
        if (OnCall is not null) await OnCall(request);
        if (Failures.Count > 0) throw Failures.Dequeue();
        return fn is null ? "Clean: " + request.RawText : fn(request, Calls);
    }
}

public sealed class Rig
{
    public FakeClock Clock { get; } = new();
    public FakeAudio Audio { get; } = new();
    public FakeTargets Targets { get; } = new();
    public FakeInsertion Insertion { get; } = new();
    public FakeClipboard Clipboard { get; } = new();
    public InMemoryTranscriptStore Store { get; } = new();
    public MemoryDiagnostics Diagnostics { get; } = new();
    public FakeStt Stt { get; set; } = new(_ => "hello world");
    public FakeTransform Transform { get; } = new();
    public InMemoryDictationSettings Settings { get; }
    public DictationCoordinator Coordinator { get; }
    public InsertionPipeline Pipeline { get; }

    public Rig(DictationOptions? options = null)
    {
        Settings = new(options ?? new DictationOptions
        {
            Segmentation = new SegmentationOptions(StartupExclusionMs: 0),
            Retry = new RetryOptions(3, 1, 1)
        });
        Pipeline = new InsertionPipeline(Targets, Insertion, Clipboard, Clock, Diagnostics);
        Coordinator = new DictationCoordinator(Audio, Targets, Stt, Transform, Store, Pipeline, Clipboard, Settings, Clock, Diagnostics);
    }

    public async Task<DictationResult> TapAsync(int speechFrames = 10)
    {
        var start = await Coordinator.StartAsync(RecordingStyle.Tap);
        Assert.True(start.Ok);
        Audio.Push(speechFrames, true);
        return await Coordinator.StopAsync();
    }
}
