using System.Threading.Channels;

namespace HighTemplar.Engine;

public sealed record TakeResult(Guid TakeId, Guid SessionId, TakeOutcome Outcome, ReasonCode Reason, Transcript? Transcript,
    InsertionOutcome Insertion, InsertionStrategy Strategy, int Retries, long DurationMs, bool UsedOfflineFallback = false);

public sealed record SessionResult(Guid SessionId, RecordingStyle Style, ReasonCode EndReason, IReadOnlyList<TakeResult> Takes);

/// <summary>
/// One coordinator for tap, hold-to-talk and hands-free. A single capture device feeds the pure segmenter while a separate loop
/// takes finished segments through Transcribing → Transforming → Inserting, so speech spoken during processing is buffered, not dropped.
/// Order is fixed: transcribe, persist the raw text, optionally transform, then insert.
/// </summary>
public sealed class DictationCoordinator
{
    sealed class Session
    {
        public Guid Id = Guid.NewGuid();
        public RecordingStyle Style;
        public DictationSettings Settings = new();
        public TargetInfo Target = new();
        public required IAudioCapture Capture;
        public CancellationTokenSource Cancel = new(), Stop = new();
        public Channel<SpeechSegment> Segments = Channel.CreateUnbounded<SpeechSegment>();
        public List<TakeResult> Takes = [];
        public volatile bool Draining;
        public ReasonCode EndReason;
        public Guid? LogiCommandId;
        /// <summary>0 while arming, 1 once the microphone is open and the session listens, 2 once a stuck start was abandoned (see <see cref="ArmingStopBudget"/>).</summary>
        public int Phase;
        /// <summary>Set once by whoever ends a session that never listened, so a late finisher of the abandoned start can never end it (or touch the state machine) a second time.</summary>
        public int Ended;
        /// <summary>
        /// Completes exactly once, after the session has ended and <see cref="SessionEnded"/> was raised: from <c>RunAsync</c> for a session that
        /// listened, or from <c>Abort</c> for one that never got past arming. Stop and cancel wait on this, never on a placeholder.
        /// </summary>
        public readonly TaskCompletionSource<SessionResult> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    readonly IAudioSource audio;
    readonly ITranscriptionProvider transcription;
    readonly ModePipeline pipeline;
    readonly IUsageMeter meter;
    readonly IOfflineTranscriber? offline;
    readonly ITranscriptStore store;
    readonly ITargetService targets;
    readonly IInsertionService insertion;
    readonly ISettingsSource settings;
    readonly IModeResolver modes;
    readonly IDiagnostics diagnostics;
    readonly IClock clock;
    readonly RetryPolicy retry;
    readonly object gate = new();
    Session? session;
    Guid? currentTake;

    /// <summary>
    /// The take being processed right now (transcribing, rewriting or inserting), or null between takes: it is set when a segment starts
    /// processing and cleared as soon as that take finishes, before <see cref="TakeCompleted"/> is raised. Control surfaces use it to
    /// tell "this text is the one being worked on" from "this is some older take".
    /// </summary>
    public Guid? CurrentTakeId { get { lock (gate) return currentTake; } }
    void SetCurrentTake(Guid? id) { lock (gate) currentTake = id; }

    public DictationCoordinator(IAudioSource audio, ITranscriptionProvider transcription, ModePipeline pipeline,
        ITranscriptStore store, ITargetService targets, IInsertionService insertion, ISettingsSource settings,
        IModeResolver modes, IDiagnostics diagnostics, IClock clock, RetryPolicy retry, IUsageMeter? meter = null, IOfflineTranscriber? offline = null)
    {
        (this.audio, this.transcription, this.pipeline, this.store, this.targets, this.insertion) =
            (audio, transcription, pipeline, store, targets, insertion);
        (this.meter, this.offline) = (meter ?? new NullUsageMeter(), offline);
        (this.settings, this.modes, this.diagnostics, this.clock, this.retry) = (settings, modes, diagnostics, clock, retry);
        Machine = new DictationStateMachine(clock);
        Machine.Changed += c => Emit(new DiagnosticEvent
        {
            Kind = DiagnosticKind.StateChanged, FromState = c.From, ToState = c.To, Reason = c.Reason,
            TakeId = CurrentTakeId, SessionId = ActiveSessionId
        });
    }

    public DictationStateMachine Machine { get; }
    /// <summary>
    /// How long stop or cancel waits for a session that is still arming (opening the target and the microphone). A driver that ignores
    /// cancellation must not hang every caller: after this the session ends as cancelled, and the late-finishing open releases its capture.
    /// </summary>
    public TimeSpan ArmingStopBudget { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>Optional in-memory record of each insertion attempt, so a missed insertion never means a lost transcript.</summary>
    public IInsertionTransactionLog? TransactionLog { get; init; }
    public bool IsActive { get { lock (gate) return session is not null; } }
    public RecordingStyle? ActiveStyle { get { lock (gate) return session?.Style; } }
    Guid ActiveSessionId { get { lock (gate) return session?.Id ?? Guid.Empty; } }
    public event Action<TakeResult>? TakeCompleted;
    public event Action<SessionResult>? SessionEnded;

    void Emit(DiagnosticEvent e)
    {
        try { diagnostics.Record(e with { Timestamp = clock.UtcNow }); }
        catch (Exception) { /* diagnostics must never break dictation */ }
    }

    /// <summary>
    /// Raises an event to every subscriber, isolating each one. A throwing UI or surface handler must never fault the session
    /// (that left the microphone open and the coordinator permanently "already running").
    /// </summary>
    static void Raise<T>(Action<T>? handlers, T arg)
    {
        if (handlers is null) return;
        foreach (var h in handlers.GetInvocationList().Cast<Action<T>>())
        {
            try { h(arg); } catch (Exception) { }
        }
    }

    public async Task<Result<Guid>> StartAsync(RecordingStyle style, Guid? logiCommandId = null, CancellationToken ct = default)
    {
        Session s;
        lock (gate)
        {
            if (session is not null) return Result<Guid>.Fail(ReasonCode.AlreadyRunning, "A dictation session is already running.");
            session = s = new Session { Capture = null!, Style = style, LogiCommandId = logiCommandId };
        }
        // A stop or cancel that arrives while the target and microphone are still being opened ends the start cleanly instead of being
        // ignored (and returning no result) until the microphone is already live.
        using var arm = CancellationTokenSource.CreateLinkedTokenSource(ct, s.Stop.Token, s.Cancel.Token);
        try
        {
            s.Settings = settings.Current;
            if (Machine.State is DictationState.Completed or DictationState.Failed) Machine.ReturnToIdle();
            Machine.Transition(DictationState.Arming);
            Emit(new DiagnosticEvent { Kind = DiagnosticKind.SessionStarted, SessionId = s.Id, Style = style, LogiCommandId = logiCommandId });

            try { s.Target = await targets.CaptureAsync(arm.Token); }
            catch (OperationCanceledException) when (arm.IsCancellationRequested) { return Abort(s, ReasonCode.Cancelled, "Start cancelled.", DictationState.Idle); }
            catch (Exception) { s.Target = new TargetInfo { Class = TargetClass.Unknown }; }

            try { s.Capture = await audio.OpenAsync(s.Settings.InputDevice, arm.Token); }
            catch (OperationCanceledException) when (arm.IsCancellationRequested) { return Abort(s, ReasonCode.Cancelled, "Start cancelled.", DictationState.Idle); }
            catch (AudioException e) { return Abort(s, e.Reason, e.Message, DictationState.Failed); }
            catch (Exception e) { return Abort(s, ReasonCode.AudioDeviceUnavailable, e.Message, DictationState.Failed); }

            // Listening is entered only by the start that still owns the session: not after a stop or cancel, and not after a stop gave up
            // waiting for this open (ArmingStopBudget) and already ended the session. A late open then lands here and only releases its capture.
            if (arm.IsCancellationRequested || Interlocked.CompareExchange(ref s.Phase, 1, 0) != 0)
            {
                // The open finished at the same moment as the stop or cancel, or long after it: release the microphone, never enter Listening.
                try { await s.Capture.DisposeAsync(); } catch (Exception) { }
                s.Capture = null!;
                return Abort(s, ReasonCode.Cancelled, "Start cancelled.", DictationState.Idle);
            }

            Machine.Transition(DictationState.Listening);
            _ = Task.Run(() => RunAsync(s));
            return Result<Guid>.Success(s.Id);
        }
        catch (Exception)
        {
            // An unexpected failure while arming (for example an invalid state transition) must release the session, or every later start would report "already running".
            if (s.Capture is not null) { try { await s.Capture.DisposeAsync(); } catch (Exception) { } }
            return Abort(s, ReasonCode.InternalError, "Dictation could not start.", DictationState.Failed);
        }
    }

    /// <summary>
    /// Ends a session that never reached Listening. It still ends like any other: the state machine settles, subscribers receive
    /// <see cref="SessionEnded"/> with an empty take list and the reason (so a HUD can say why), and anyone waiting in stop or cancel is released.
    /// </summary>
    Result<Guid> Abort(Session s, ReasonCode reason, string message, DictationState state)
    {
        // Exactly once per session. A start whose stop already gave up on it ends here a second time when its slow open finally returns;
        // by then a new session may be running, so it must not move the state machine or release the new session.
        if (Interlocked.Exchange(ref s.Ended, 1) != 0) return Result<Guid>.Fail(reason, message);
        Machine.TryTransition(state, reason);
        lock (gate) { if (ReferenceEquals(session, s)) session = null; }
        Emit(new DiagnosticEvent { Kind = DiagnosticKind.SessionEnded, SessionId = s.Id, Style = s.Style, Reason = reason, LogiCommandId = s.LogiCommandId });
        var result = new SessionResult(s.Id, s.Style, reason, []);
        Raise(SessionEnded, result);
        s.Done.TrySetResult(result);
        return Result<Guid>.Fail(reason, message);
    }

    /// <summary>Tap stop or hold release: stop capturing, process what was heard, then end. Returns when the session is finished.</summary>
    public async Task<SessionResult?> StopAsync()
    {
        Session? s;
        lock (gate) s = session;
        if (s is null) return null;
        s.Stop.Cancel();
        return await EndedAsync(s);
    }

    /// <summary>
    /// Waits for the session to end. While it is still arming the wait is bounded by <see cref="ArmingStopBudget"/>: past that the stuck start is
    /// abandoned and the session completes as cancelled (a capture that opens later is disposed by the start, never listened to). Once
    /// listening, ending means finishing the take in hand, which is waited for as long as it takes.
    /// </summary>
    async Task<SessionResult> EndedAsync(Session s)
    {
        if (!s.Done.Task.IsCompleted && Volatile.Read(ref s.Phase) == 0)
        {
            using var budget = new CancellationTokenSource();
            var first = await Task.WhenAny(s.Done.Task, Task.Delay(ArmingStopBudget, budget.Token));
            budget.Cancel();
            if (first != s.Done.Task && Interlocked.CompareExchange(ref s.Phase, 2, 0) == 0)
                Abort(s, ReasonCode.Cancelled, "Start cancelled.", DictationState.Idle);
        }
        return await s.Done.Task;
    }

    /// <summary>Discard unprocessed audio and cancel in-flight provider calls. Transcripts already stored are kept.</summary>
    public async Task<SessionResult?> CancelAsync()
    {
        Session? s;
        lock (gate) s = session;
        if (s is null) return null;
        s.EndReason = ReasonCode.Cancelled;
        s.Cancel.Cancel();
        return await EndedAsync(s);
    }

    async Task<SessionResult> RunAsync(Session s)
    {
        SessionResult? result = null;
        try
        {
            try
            {
                var pump = PumpAsync(s);
                var process = ProcessAsync(s);
                try { await Task.WhenAll(pump, process); }
                catch (Exception) { if (s.EndReason == ReasonCode.None) s.EndReason = ReasonCode.InternalError; }
            }
            finally
            {
                try { await s.Capture.DisposeAsync(); } catch (Exception) { }
            }
            if (s.EndReason == ReasonCode.None && s.Takes.Count == 0) s.EndReason = ReasonCode.NoSpeechDetected;

            if (s.EndReason == ReasonCode.Cancelled) Machine.TryTransition(DictationState.Idle, ReasonCode.Cancelled);
            else if (Machine.State is DictationState.Listening) Machine.TryTransition(DictationState.Idle, s.EndReason);
            else if (s.EndReason is ReasonCode.AudioDeviceUnavailable) Machine.TryTransition(DictationState.Failed, s.EndReason);
            SetCurrentTake(null);

            result = new SessionResult(s.Id, s.Style, s.EndReason, s.Takes.ToArray());
            lock (gate) session = null;
            Emit(new DiagnosticEvent { Kind = DiagnosticKind.SessionEnded, SessionId = s.Id, Style = s.Style, Reason = s.EndReason, LogiCommandId = s.LogiCommandId });
            Raise(SessionEnded, result);
            return result;
        }
        finally
        {
            // Whatever happened above, release the session and everyone waiting in stop or cancel exactly once.
            lock (gate) { if (ReferenceEquals(session, s)) session = null; }
            s.Done.TrySetResult(result ?? new SessionResult(s.Id, s.Style, ReasonCode.InternalError, s.Takes.ToArray()));
        }
    }

    async Task PumpAsync(Session s)
    {
        var o = new SegmenterOptions
        {
            PauseMs = s.Settings.PauseMs, HardLimitMs = s.Settings.HardEndMs, Sensitivity = s.Settings.Sensitivity,
            // Hold-to-talk and a tap without silence-stop end only when the user says so.
            CutOnPause = s.Style == RecordingStyle.HandsFree || (s.Style == RecordingStyle.Tap && s.Settings.SilenceStop)
        };
        var segmenter = new SpeechSegmenter(o);
        var idle = new IdleMonitor(clock, s.Settings.IdleStopMs);
        var level = new AudioLevelMeter();
        long frames = 0, voicedFrames = 0, frameMs = 100;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(s.Stop.Token, s.Cancel.Token);
        try
        {
            await foreach (var frame in s.Capture.FramesAsync(linked.Token))
            {
                var step = segmenter.Push(frame);
                level.Add(frame.Samples);
                frames++; if (step.Voiced) voicedFrames++;
                frameMs = frame.SampleRate > 0 ? frame.Samples.Length * 1000L / frame.SampleRate : frameMs;
                if (step.Voiced) idle.NoteSpeech();
                bool endsSession = false;
                if (step.Segment is { } seg)
                {
                    endsSession = s.Style == RecordingStyle.Tap && seg.Cause == SegmentCause.Pause;
                    if (endsSession) s.Draining = true;
                    await s.Segments.Writer.WriteAsync(seg);
                }
                if (endsSession) break;
                if (s.Style != RecordingStyle.Hold && idle.IsExpired)
                {
                    s.EndReason = ReasonCode.IdleStopped;
                    break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (AudioException e) { if (s.EndReason == ReasonCode.None) s.EndReason = e.Reason; }
        catch (Exception) { if (s.EndReason == ReasonCode.None) s.EndReason = ReasonCode.AudioDeviceUnavailable; }
        finally
        {
            // Mic level evidence: separates "the microphone was silent" from "the voice detector was too strict". Numbers only.
            Emit(new DiagnosticEvent { Kind = DiagnosticKind.AudioLevel, SessionId = s.Id, PeakPercent = level.PeakPercent, RmsPercent = level.RmsPercent,
                VoicedMs = voicedFrames * frameMs, DurationMs = frames * frameMs });
            s.Draining = true;
            if (!s.Cancel.IsCancellationRequested && segmenter.Flush() is { } tail) s.Segments.Writer.TryWrite(tail);
            s.Segments.Writer.TryComplete();
        }
    }

    async Task ProcessAsync(Session s)
    {
        await foreach (var segment in s.Segments.Reader.ReadAllAsync())
        {
            if (s.Cancel.IsCancellationRequested) continue; // discard queued audio
            var take = await ProcessSegmentAsync(s, segment);
            s.Takes.Add(take);
            SetCurrentTake(null); // the take is finished: "current" means in progress, so the Listening and Idle transitions after it carry no take id
            Raise(TakeCompleted, take);
            if (!s.Draining && !s.Cancel.IsCancellationRequested) Machine.TryTransition(DictationState.Listening);
        }
    }

    async Task<TakeResult> ProcessSegmentAsync(Session s, SpeechSegment segment)
    {
        Guid takeId = Guid.NewGuid(); SetCurrentTake(takeId);
        var started = clock.UtcNow;
        var ct = s.Cancel.Token;
        int retries = 0;
        var cfg = settings.Current;

        TakeResult Finish(TakeOutcome outcome, ReasonCode reason, Transcript? t = null,
            InsertionOutcome ins = InsertionOutcome.NotAttempted, InsertionStrategy strategy = InsertionStrategy.None)
        {
            Machine.TryTransition(outcome switch
            {
                TakeOutcome.Failed => DictationState.Failed,
                TakeOutcome.Cancelled => DictationState.Idle,
                _ => DictationState.Completed
            }, reason);
            long ms = (long)(clock.UtcNow - started).TotalMilliseconds;
            Emit(new DiagnosticEvent
            {
                Kind = DiagnosticKind.TakeCompleted, SessionId = s.Id, TakeId = takeId, Outcome = outcome, Reason = reason,
                RetryCount = retries, DurationMs = ms, TargetClass = s.Target.Class, Insertion = ins, Strategy = strategy,
                Transform = t?.Transform ?? TransformOutcome.NotAttempted, Provider = t?.Provider ?? ProviderId.None, LogiCommandId = s.LogiCommandId
            });
            return new TakeResult(takeId, s.Id, outcome, reason, t, ins, strategy, retries, ms, t?.Provider == ProviderId.OfflineWhisper && transcription.Id != ProviderId.OfflineWhisper);
        }

        try
        {
            Machine.Transition(DictationState.Segmenting);
            if (segment.DurationMs < 500) return Finish(TakeOutcome.NothingToInsert, ReasonCode.AudioTooShort);

            // 1. Transcribe (bounded, classified retry).
            Machine.Transition(DictationState.Transcribing);
            byte[] wav = Wav.Encode(segment.Samples, segment.SampleRate);
            RetryOutcome<string> stt;
            var sttProvider = transcription.Id;
            bool fellBack = false;
            bool cloud = transcription.Id != ProviderId.OfflineWhisper;
            try
            {
                if (cloud && meter.Snapshot(cfg.Caps).AudioFraction >= 1)
                {
                    // The daily audio cap is checked BEFORE the provider is called. Offline Whisper is never capped, so it takes the take when
                    // it can; otherwise the take fails with the cap reason and the cloud is not contacted at all.
                    if (offline is { IsAvailable: true })
                    {
                        stt = await retry.ExecuteAsync(c => offline.TranscribeAsync(new(wav, cfg.VocabularyHints), c), ct);
                        sttProvider = ProviderId.OfflineWhisper; fellBack = stt.Ok;
                        Emit(new DiagnosticEvent { Kind = DiagnosticKind.TranscriptionResult, SessionId = s.Id, TakeId = takeId, Provider = ProviderId.OfflineWhisper,
                            RetryCount = stt.Retries, Reason = ReasonCode.DailyCapReached, UsedFallback = true });
                    }
                    else stt = new(false, default, ReasonCode.DailyCapReached, "The daily audio cap is reached.", 0);
                }
                else
                {
                    // Each attempt is admitted against the per-minute, per-hour and per-day provider limits first (waiting a few seconds for a slot
                    // when that is enough); a full window fails the attempt locally, with no provider call, and takes the offline path below.
                    double audioSeconds = segment.DurationMs / 1000.0;
                    stt = await retry.ExecuteAsync(async c =>
                    {
                        if (cloud) await ProviderLimiting.AdmitSpeechOrThrowAsync(meter, audioSeconds, cfg.Caps, c);
                        return await transcription.TranscribeAsync(new(wav, cfg.VocabularyHints), c);
                    }, ct);
                    // Only a successful cloud call is usage: a failed or rate-limited attempt returned no audio minutes, and an offline
                    // transcription never touches the cloud cap. The rate-limit hit is still counted so the owner can see it.
                    bool rateLimited = stt.Reason == ReasonCode.ProviderRateLimited;
                    if (cloud && (stt.Ok || rateLimited))
                        meter.RecordSpeech(stt.Ok ? 1 : 0, stt.Ok ? segment.DurationMs / 1000.0 : 0, rateLimited);
                    // Offline fallback: only when the cloud is rate limited or unreachable, never in parallel with it.
                    if (!stt.Ok && offline is { IsAvailable: true } && cloud
                        && stt.Reason is ReasonCode.ProviderRateLimited or ReasonCode.ProviderLimitReached or ReasonCode.ProviderTimeout or ReasonCode.ProviderUnavailable or ReasonCode.ProviderNetwork)
                    {
                        var cloudReason = stt.Reason;
                        int cloudRetries = stt.Retries;
                        var local = await retry.ExecuteAsync(c => offline.TranscribeAsync(new(wav, cfg.VocabularyHints), c), ct);
                        if (local.Ok) { stt = local with { Attempts = local.Attempts + cloudRetries + 1 }; sttProvider = ProviderId.OfflineWhisper; fellBack = true; }
                        Emit(new DiagnosticEvent { Kind = DiagnosticKind.TranscriptionResult, SessionId = s.Id, TakeId = takeId, Provider = ProviderId.OfflineWhisper,
                            RetryCount = local.Retries, Reason = cloudReason, UsedFallback = true });
                    }
                }
            }
            finally { Array.Clear(wav); }
            retries += stt.Retries;
            Emit(new DiagnosticEvent { Kind = DiagnosticKind.TranscriptionResult, SessionId = s.Id, TakeId = takeId, Provider = sttProvider,
                RetryCount = stt.Retries, Reason = stt.Reason, DurationMs = (long)(clock.UtcNow - started).TotalMilliseconds, UsedFallback = fellBack });
            if (!stt.Ok) return Finish(TakeOutcome.Failed, stt.Reason);

            // 2. Empty or punctuation-only takes are never stored as transcripts or inserted.
            string heard = stt.Value!.Trim();
            var hygiene = TextHygiene.Check(heard);
            if (hygiene != ReasonCode.None) return Finish(TakeOutcome.NothingToInsert, hygiene);
            // A spoken prefix ("Grocery: ...") picks the mode and is not part of the content.
            var routed = PrefixRouter.Route(heard);
            string raw = routed?.Remainder ?? heard;

            // 3. Durable before any rewrite or insertion.
            var mode = routed?.Mode ?? modes.Resolve(raw, s.Target.AppLabel, cfg);
            // Where is the owner now? The destination captured at session start can be stale by the time a later take of a hands-free (or
            // silence-stopped) session is spoken, so protection is decided per take, before the first save and before any rewrite.
            bool protectedNow = await IsProtectedNowAsync(s, ct);
            var transcript = new Transcript
            {
                Id = Guid.NewGuid(), TakeId = takeId, Captured = clock.UtcNow, RawText = raw, Mode = mode,
                Provider = sttProvider, TargetApp = s.Target.AppLabel, HeardText = routed is null ? null : heard,
                // Sticky from the first save: the take is masked everywhere before any insertion result exists.
                ProtectedDestination = protectedNow
            };
            try { await store.SaveAsync(transcript, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                Emit(new DiagnosticEvent { Kind = DiagnosticKind.Persistence, SessionId = s.Id, TakeId = takeId, Reason = ReasonCode.PersistenceFailed });
                return Finish(TakeOutcome.Failed, ReasonCode.PersistenceFailed, transcript);
            }

            // 4. Optional rewrite. A failure keeps the raw transcript untouched.
            Machine.Transition(DictationState.Transforming);
            // Words dictated into a password or protected field are never sent to a rewrite provider (the audio itself already had to be transcribed).
            var rewrite = protectedNow
                ? new ModeOutcome(TransformOutcome.Skipped, null, ReasonCode.None, 0, ProviderId.None, ModeCatalog.Get(mode).Mode, ContextPack.Empty)
                : await pipeline.RunAsync(new ModeRequest(raw, mode, s.Target, cfg, s.Id, takeId), ct);
            retries += rewrite.Retries;
            transcript = transcript with { Mode = rewrite.EffectiveMode, Transform = rewrite.Outcome, TransformReason = rewrite.Reason,
                TransformedText = rewrite.Outcome == TransformOutcome.Succeeded ? rewrite.Text : null, TransformProvider = rewrite.By };
            Emit(new DiagnosticEvent { Kind = DiagnosticKind.TransformResult, SessionId = s.Id, TakeId = takeId, Provider = rewrite.By,
                Transform = rewrite.Outcome, RetryCount = rewrite.Retries, Reason = rewrite.Reason, ClipboardUsed = rewrite.Pack.ClipboardUsed });
            transcript = await Update(s, transcript, ct);

            // 5. Decide what to do with it.
            bool transformFailed = transcript.Transform == TransformOutcome.Failed;
            switch (cfg.InsertPreference)
            {
                case InsertPreference.HoldForReview:
                    return await Hold(s, transcript, ReasonCode.HeldForReview, ct, Finish);
                case InsertPreference.InsertTransformed when transformFailed:
                    return await Hold(s, transcript, ReasonCode.TransformFailed, ct, Finish);
                case InsertPreference.CopyOnly when protectedNow:
                {
                    // Copy-only must not put a password-field dictation on the clipboard either: the planner refuses protected fields under every policy.
                    Machine.Transition(DictationState.Inserting);
                    var refusedCopy = new InsertionResult(InsertionOutcome.Refused, ReasonCode.TargetProtectedField, InsertionStrategy.None);
                    transcript = await Update(s, transcript with { LastInsertion = Record(refusedCopy) }, ct);
                    LogTransaction(takeId, s.Target, transcript.BestText, refusedCopy, isProtected: true);
                    return Finish(TakeOutcome.Held, ReasonCode.TargetProtectedField, transcript, refusedCopy.Outcome);
                }
                case InsertPreference.CopyOnly:
                {
                    Machine.Transition(DictationState.Inserting);
                    var copied = await SafeCopy(transcript.BestText, ct);
                    transcript = await Update(s, transcript with { LastInsertion = Record(copied) }, ct);
                    return copied.Outcome == InsertionOutcome.CopiedOnly
                        ? Finish(TakeOutcome.CopiedOnly, ReasonCode.CopiedOnly, transcript, copied.Outcome, InsertionStrategy.CopyOnly)
                        : Finish(TakeOutcome.Failed, copied.Reason, transcript, copied.Outcome, InsertionStrategy.CopyOnly);
                }
            }

            // 6. Verify the destination, then insert. Never claim success from queued input alone.
            Machine.Transition(DictationState.Inserting);
            TargetInfo observed;
            try { observed = await targets.ObserveAsync(s.Target, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { observed = s.Target with { WindowExists = false }; }
            // A take that was protected when it was spoken stays refused even if focus has since moved to an ordinary field.
            var check = protectedNow ? ReasonCode.TargetProtectedField : TargetEvaluator.Evaluate(s.Target, observed);
            Emit(new DiagnosticEvent { Kind = DiagnosticKind.TargetCheck, SessionId = s.Id, TakeId = takeId, Reason = check, TargetClass = observed.Class });
            bool degradable = TargetEvaluator.IsDegradable(check); // service falls back to copy-only
            bool protectedTarget = protectedNow || check == ReasonCode.TargetProtectedField || observed.IsProtectedField || s.Target.IsProtectedField;
            if (protectedTarget && !transcript.ProtectedDestination) transcript = transcript with { ProtectedDestination = true };
            if (check != ReasonCode.None && !degradable)
            {
                var refused = new InsertionResult(check == ReasonCode.TargetProtectedField ? InsertionOutcome.Refused : InsertionOutcome.Held, check, InsertionStrategy.None);
                transcript = await Update(s, transcript with { LastInsertion = Record(refused) }, ct);
                LogTransaction(takeId, observed, transcript.BestText, refused, protectedTarget);
                return Finish(TakeOutcome.Held, check, transcript, refused.Outcome);
            }

            InsertionResult result;
            try { result = await insertion.InsertAsync(new InsertionRequest(observed, transcript.BestText, cfg.ClipboardPolicy, takeId), ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { result = new(InsertionOutcome.Failed, ReasonCode.InsertionFailed, InsertionStrategy.None); }
            Emit(new DiagnosticEvent { Kind = DiagnosticKind.InsertionResult, SessionId = s.Id, TakeId = takeId, Insertion = result.Outcome,
                Strategy = result.Strategy, Reason = result.Reason, ClipboardReason = result.ClipboardReason, TargetClass = observed.Class });
            if (result.Reason == ReasonCode.TargetProtectedField) { protectedTarget = true; if (!transcript.ProtectedDestination) transcript = transcript with { ProtectedDestination = true }; }
            transcript = await Update(s, transcript with { LastInsertion = Record(result) }, ct);
            LogTransaction(takeId, observed, transcript.BestText, result, protectedTarget);

            return result.Outcome switch
            {
                InsertionOutcome.Confirmed => Finish(TakeOutcome.Inserted, ReasonCode.None, transcript, result.Outcome, result.Strategy),
                InsertionOutcome.Unconfirmed => Finish(TakeOutcome.InsertionUnconfirmed, result.ClipboardReason == ReasonCode.ClipboardRestored ? ReasonCode.ClipboardRestored : ReasonCode.InsertionUnconfirmed, transcript, result.Outcome, result.Strategy),
                InsertionOutcome.CopiedOnly => Finish(TakeOutcome.CopiedOnly, result.Reason == ReasonCode.None ? ReasonCode.CopiedOnly : result.Reason, transcript, result.Outcome, result.Strategy),
                InsertionOutcome.Refused or InsertionOutcome.Held => Finish(TakeOutcome.Held, result.Reason, transcript, result.Outcome, result.Strategy),
                _ => Finish(TakeOutcome.Failed, result.Reason == ReasonCode.None ? ReasonCode.InsertionFailed : result.Reason, transcript, result.Outcome, result.Strategy)
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Finish(TakeOutcome.Cancelled, ReasonCode.Cancelled);
        }
        catch (Exception)
        {
            // Anything unexpected ends this take as failed. The session keeps listening, and a transcript stored before the failure stays recoverable.
            return Finish(TakeOutcome.Failed, ReasonCode.InternalError);
        }
    }

    /// <summary>
    /// Whether the words of the take being processed belong to a protected destination, judged from where the owner is now: the captured
    /// destination, or a fresh observation of the foreground. Fails closed: an observation that throws counts as protected, because a failed
    /// check cannot show that the field is not a password field. One extra observation per take; a destination already known protected skips it.
    /// </summary>
    async Task<bool> IsProtectedNowAsync(Session s, CancellationToken ct)
    {
        if (s.Target.IsProtectedField) return true;
        try { return TargetEvaluator.Evaluate(s.Target, await targets.ObserveAsync(s.Target, ct)) == ReasonCode.TargetProtectedField; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return true; }
    }

    /// <summary>
    /// Records an insertion attempt for the recovery screen. For a protected destination the dictated words are never kept in the log
    /// (empty intended and recovery text): the transcript store holds them, masked by its sticky protected flag.
    /// </summary>
    void LogTransaction(Guid takeId, TargetInfo target, string text, InsertionResult r, bool isProtected)
    {
        if (isProtected) text = "";
        try { TransactionLog?.Add(new InsertionTransaction(takeId, target, text, r.Strategy, r.Outcome, r.Reason, text)); }
        catch (Exception) { /* the log must never break dictation */ }
    }

    InsertionRecord Record(InsertionResult r) => new(r.Outcome, r.Reason, r.Strategy, clock.UtcNow);

    async Task<TakeResult> Hold(Session s, Transcript t, ReasonCode reason, CancellationToken ct,
        Func<TakeOutcome, ReasonCode, Transcript?, InsertionOutcome, InsertionStrategy, TakeResult> finish)
    {
        t = await Update(s, t with { LastInsertion = new(InsertionOutcome.Held, reason, InsertionStrategy.None, clock.UtcNow) }, ct);
        return finish(TakeOutcome.Held, reason, t, InsertionOutcome.Held, InsertionStrategy.None);
    }

    async Task<InsertionResult> SafeCopy(string text, CancellationToken ct)
    {
        try { return await insertion.CopyAsync(text, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return new(InsertionOutcome.Failed, ReasonCode.InsertionFailed, InsertionStrategy.CopyOnly); }
    }

    /// <summary>Persist a changed transcript. The raw text is already durable, so a failure here is logged, not fatal.</summary>
    async Task<Transcript> Update(Session s, Transcript t, CancellationToken ct)
    {
        try { await store.SaveAsync(t, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { Emit(new DiagnosticEvent { Kind = DiagnosticKind.Persistence, SessionId = s.Id, TakeId = t.TakeId, Reason = ReasonCode.PersistenceFailed }); }
        return t;
    }
}
