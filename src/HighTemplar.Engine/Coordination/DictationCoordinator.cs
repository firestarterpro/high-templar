namespace HighTemplar.Engine;

public sealed record DictationResult(DictationState FinalState, ReasonCode Reason, IReadOnlyList<Transcript> Transcripts);

/// <summary>
/// The single coordinator for tap, hold-to-talk and hands-free. One state machine, one pipeline.
/// Order inside a take: transcribe, persist raw, transform, then insert/copy/hold.
/// </summary>
public sealed class DictationCoordinator
{
    readonly IAudioCapture _audio;
    readonly ITargetTracker _targets;
    readonly ITranscriptionProvider _stt;
    readonly ITransformProvider _transform;
    readonly ITranscriptStore _store;
    readonly InsertionPipeline _pipeline;
    readonly IClipboardService _clipboard;
    readonly IDictationSettings _settings;
    readonly IClock _clock;
    readonly IDiagnostics _diag;
    readonly object _gate = new();

    CancellationTokenSource? _cts;
    Task<DictationResult>? _session;
    TargetSnapshot? _start;
    Guid _sessionId;
    bool _userSelectedOther;
    IdleMonitor? _idle;

    public DictationStateMachine Machine { get; }
    public DictationState State => Machine.State;
    public event EventHandler<StateChange>? StateChanged;
    public event EventHandler<Transcript>? TranscriptUpdated;

    public DictationCoordinator(IAudioCapture audio, ITargetTracker targets, ITranscriptionProvider stt,
        ITransformProvider transform, ITranscriptStore store, InsertionPipeline pipeline, IClipboardService clipboard,
        IDictationSettings settings, IClock clock, IDiagnostics? diagnostics = null)
    {
        (_audio, _targets, _stt, _transform, _store, _pipeline, _clipboard, _settings, _clock) =
            (audio, targets, stt, transform, store, pipeline, clipboard, settings, clock);
        _diag = diagnostics ?? new NullDiagnostics();
        Machine = new DictationStateMachine(clock);
        Machine.Changed += (s, c) =>
        {
            _diag.Record(new StateChangedEvent(_sessionId, c.At, c.From, c.To, c.Reason));
            StateChanged?.Invoke(this, c);
        };
    }

    public bool IsActive { get { lock (_gate) return _session is { IsCompleted: false }; } }

    /// <summary>Mark that the user deliberately moved to another destination (insertion will report it).</summary>
    public void NoteUserSelectedOtherTarget() => _userSelectedOther = true;

    public async Task<Outcome> StartAsync(RecordingStyle style, string deviceId = "", CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_session is { IsCompleted: false }) return Outcome.Fail(ReasonCode.AlreadyActive);
            _sessionId = Guid.NewGuid();
            _userSelectedOther = false;
            if (!Machine.TryTransition(DictationState.Arming)) return Outcome.Fail(ReasonCode.AlreadyActive);
        }
        try
        {
            _start = await _targets.CaptureAsync(ct);
            _diag.Record(new TargetCapturedEvent(_sessionId, _clock.UtcNow, _start.ProcessName, _start.CapabilityClass));
            await _audio.StartAsync(new AudioCaptureOptions(deviceId), ct);
        }
        catch (OperationCanceledException)
        {
            Machine.Reset();
            return Outcome.Fail(ReasonCode.Cancelled);
        }
        catch (Exception)
        {
            Machine.TryTransition(DictationState.Failed, ReasonCode.AudioDeviceUnavailable);
            _diag.Record(new TakeFailedEvent(_sessionId, _clock.UtcNow, ReasonCode.AudioDeviceUnavailable, 0));
            return Outcome.Fail(ReasonCode.AudioDeviceUnavailable);
        }
        _cts = new CancellationTokenSource();
        _idle = new IdleMonitor(_clock, _settings.Current.Segmentation.IdleStopMs);
        Machine.Transition(DictationState.Listening);
        var token = _cts.Token;
        lock (_gate) _session = Task.Run(() => RunAsync(style, token));
        return Outcome.Success;
    }

    /// <summary>Tap stop, hold release, or hands-free stop. Returns after the final take is processed.</summary>
    public async Task<DictationResult> StopAsync()
    {
        Task<DictationResult>? s;
        lock (_gate) s = _session;
        if (s is null) return new(State, ReasonCode.NotActive, []);
        await _audio.StopAsync();
        return await s;
    }

    public async Task CancelAsync()
    {
        Task<DictationResult>? s;
        lock (_gate) s = _session;
        _cts?.Cancel();
        try { await _audio.StopAsync(); } catch { }
        if (s is not null) { try { await s; } catch { } }
        Machine.Reset(ReasonCode.Cancelled);
    }

    async Task<DictationResult> RunAsync(RecordingStyle style, CancellationToken ct)
    {
        var results = new List<Transcript>();
        var last = ReasonCode.None;
        long began = _clock.NowMs;
        var opts = _settings.Current;
        bool handsFree = style == RecordingStyle.HandsFree;
        var segmenter = new Segmenter(opts.Segmentation, pauseStops: handsFree);
        var idle = _idle!;
        var frames = new List<AudioFrame>();

        async Task Take(SegmentResult seg)
        {
            var pcm = Extract(frames, seg.StartMs, seg.EndMs);
            frames.RemoveAll(f => f.EndMs <= seg.NextStartMs);
            var (t, reason) = await ProcessTakeAsync(pcm, ct);
            if (t is not null) results.Add(t);
            last = reason;
            if (handsFree && !ct.IsCancellationRequested) Machine.TryTransition(DictationState.Listening);
        }

        try
        {
            await foreach (var frame in _audio.ReadFramesAsync(ct))
            {
                frames.Add(frame);
                if (frame.IsSpeech) idle.NoteActivity();
                var seg = segmenter.Feed(new FrameInfo(frame.StartMs, frame.DurationMs, frame.IsSpeech), frame.NoiseFloor);
                if (seg.Kind == SegmentKind.Segment) await Take(seg);
                else if (handsFree && idle.IsIdle && !segmenter.HeardSpeech)
                {
                    last = ReasonCode.IdleTimeout;
                    await _audio.StopAsync();
                    break;
                }
            }
            var tail = segmenter.Flush();
            if (tail.Kind == SegmentKind.Segment) await Take(tail);
            else if (Machine.State == DictationState.Listening)
            {
                if (last == ReasonCode.None) last = style == RecordingStyle.HandsFree ? ReasonCode.IdleTimeout : ReasonCode.NoSpeechDetected;
                Machine.TryTransition(DictationState.Completed, last);
            }
        }
        catch (OperationCanceledException)
        {
            Machine.Reset(ReasonCode.Cancelled);
            return new(DictationState.Idle, ReasonCode.Cancelled, results);
        }
        catch (Exception)
        {
            last = ReasonCode.AudioCaptureFailed;
            Machine.TryTransition(DictationState.Failed, last);
        }
        if (Machine.State == DictationState.Failed)
            _diag.Record(new TakeFailedEvent(_sessionId, _clock.UtcNow, last, _clock.NowMs - began));
        return new(Machine.State, last, results);
    }

    static byte[] Extract(List<AudioFrame> frames, long start, long end)
    {
        using var ms = new MemoryStream();
        foreach (var f in frames)
            if (f.EndMs > start && f.StartMs < end) ms.Write(f.Pcm16.Span);
        return ms.ToArray();
    }

    async Task<(Transcript?, ReasonCode)> ProcessTakeAsync(byte[] pcm, CancellationToken ct)
    {
        var opts = _settings.Current;
        Guid take = _sessionId;
        long began = _clock.NowMs;
        Machine.TryTransition(DictationState.Segmenting);
        Machine.TryTransition(DictationState.Transcribing);

        var stt = await RetryPolicy.ExecuteAsync(
            c => _stt.TranscribeAsync(new(Wav.Encode(pcm, _audio.SampleRate), opts.Vocabulary), c), opts.Retry, _clock, ct);
        _diag.Record(new ProviderCallEvent(take, _clock.UtcNow, _stt.Name, "transcribe", stt.Attempts, stt.Ok, stt.Reason));
        if (!stt.Ok) return Fail(null, stt.Reason == ReasonCode.InternalError ? ReasonCode.TranscriptionFailed : stt.Reason, began);

        string raw = stt.Value!.Trim();
        if (TextRules.IsEmptyTake(raw))
        {
            Machine.TryTransition(DictationState.Completed, ReasonCode.EmptyTake);
            return (null, ReasonCode.EmptyTake);
        }

        // Raw becomes durable before any rewrite or insertion.
        var transcript = new Transcript(Guid.NewGuid(), _clock.UtcNow, opts.Mode, raw, null, TranscriptStatus.Transcribed,
            TargetProcess: _start?.ProcessName ?? "");
        try { await _store.SaveAsync(transcript, ct); }
        catch (Exception) when (!ct.IsCancellationRequested) { return Fail(null, ReasonCode.PersistenceFailed, began); }
        TranscriptUpdated?.Invoke(this, transcript);

        Machine.TryTransition(DictationState.Transforming);
        var category = TransformCategory.NotRequired;
        if (opts.Mode != DictationMode.Raw)
        {
            var tr = await RetryPolicy.ExecuteAsync(c => _transform.TransformAsync(new(raw, opts.Mode, opts.Hints), c), opts.Retry, _clock, ct);
            _diag.Record(new ProviderCallEvent(take, _clock.UtcNow, _transform.Name, "transform", tr.Attempts, tr.Ok, tr.Reason));
            if (tr.Ok && !TextRules.IsEmptyTake(tr.Value))
            {
                category = TransformCategory.Succeeded;
                transcript = transcript with { TransformedText = tr.Value!.Trim(), Status = TranscriptStatus.Transformed };
            }
            else
            {
                category = opts.InsertPreference is InsertPreference.InsertRawOnTransformFailure or InsertPreference.CopyOnly
                    ? TransformCategory.FailedFellBackToRaw : TransformCategory.FailedHeld;
                transcript = transcript with { Status = TranscriptStatus.TransformFailed, Reason = tr.Ok ? ReasonCode.TransformIncomplete : ReasonCode.TransformFailed };
            }
            await SafeSave(transcript, ct);
        }
        _diag.Record(new TransformResultEvent(take, _clock.UtcNow, category, opts.Mode));

        switch (opts.InsertPreference)
        {
            case InsertPreference.HoldForReview:
                transcript = transcript with { Status = TranscriptStatus.HeldForReview, Reason = ReasonCode.HeldForReview };
                await SafeSave(transcript, ct);
                Machine.TryTransition(DictationState.Completed, ReasonCode.HeldForReview);
                return (transcript, ReasonCode.HeldForReview);

            case InsertPreference.CopyOnly:
                return await CopyAsync(transcript, take, began, ct);
        }

        if (category == TransformCategory.FailedHeld)
        {
            Machine.TryTransition(DictationState.Failed, ReasonCode.TransformFailed);
            _diag.Record(new TakeFailedEvent(take, _clock.UtcNow, ReasonCode.TransformFailed, _clock.NowMs - began));
            return (transcript, ReasonCode.TransformFailed);
        }

        string text = transcript.Status == TranscriptStatus.Transformed ? transcript.TransformedText! : transcript.RawText;
        Machine.TryTransition(DictationState.Inserting);
        var outcome = await _pipeline.InsertAsync(take, text, _start!, opts.ClipboardPolicy, _userSelectedOther, ct);
        transcript = transcript with
        {
            Status = outcome.Status switch
            {
                InsertionStatus.Inserted => TranscriptStatus.Inserted,
                InsertionStatus.Copied => TranscriptStatus.Copied,
                _ => TranscriptStatus.InsertFailed
            },
            Reason = outcome.Reason
        };
        await SafeSave(transcript, ct);
        TranscriptUpdated?.Invoke(this, transcript);
        if (outcome.IsSuccess) Machine.TryTransition(DictationState.Completed, outcome.Reason);
        else
        {
            Machine.TryTransition(DictationState.Failed, outcome.Reason);
            _diag.Record(new TakeFailedEvent(take, _clock.UtcNow, outcome.Reason, _clock.NowMs - began));
        }
        return (transcript, outcome.Reason);
    }

    async Task<(Transcript?, ReasonCode)> CopyAsync(Transcript t, Guid take, long began, CancellationToken ct)
    {
        try
        {
            await _clipboard.SetTextAsync(t.BestText, false, ct);
            t = t with { Status = TranscriptStatus.Copied };
            await SafeSave(t, ct);
            Machine.TryTransition(DictationState.Completed);
            return (t, ReasonCode.None);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return Fail(t, ReasonCode.ClipboardUnavailable, began);
        }
    }

    async Task SafeSave(Transcript t, CancellationToken ct)
    {
        try { await _store.SaveAsync(t, ct); } catch (Exception) when (!ct.IsCancellationRequested) { }
        TranscriptUpdated?.Invoke(this, t);
    }

    (Transcript?, ReasonCode) Fail(Transcript? t, ReasonCode reason, long began)
    {
        Machine.TryTransition(DictationState.Failed, reason);
        _diag.Record(new TakeFailedEvent(_sessionId, _clock.UtcNow, reason, _clock.NowMs - began));
        return (t, reason);
    }
}
