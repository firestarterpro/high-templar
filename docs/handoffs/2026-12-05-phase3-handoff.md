# High Templar 2.0: Phase 3 handoff (Engine, Application, Persistence, Providers, Tests)

Date: 2026-12-05. Branch: `feature/winui3-2-0-phase3` (from `feature/winui3-2-0`).

## What was built

- `HighTemplar.sln` (root). Excludes the prototype `HighTemplar.csproj`. The prototype csproj got one edit: `Compile/None/EmbeddedResource Remove` for `src/**`, `tests/**`, `.claude/**`, `Recycle Bin/**`. It still builds on its own (verified).
- `src/HighTemplar.Engine` (net8.0, no Windows deps)
  - `DictationStateMachine`: Idle, Arming, Listening, Segmenting, Transcribing, Transforming, Inserting, Completed/Failed with a validated table; `Reset` returns any state to Idle (cancel).
  - `DictationCoordinator`: one coordinator for Tap, HoldToTalk, HandsFree. Order per take: transcribe, persist raw, transform, insert/copy/hold. Cancellation via `CancelAsync`. Hands-free ends on idle (injectable `IClock`).
  - `Transcript` (raw and transformed kept separately, status, reason). `ReasonCode` enum with the eight target reasons plus provider/audio/transform/insert/clipboard/persistence reasons; `Reasons.Describe` gives readable text.
  - Segmentation (pure): startup exclusion window, pre-roll/overlap buffer, adaptive pause, hard limit cuts at nearest silence (forced cut only after a grace period), `IdleMonitor`.
  - `RetryPolicy` with transient vs permanent classification (`ProviderException`).
  - `RecentTranscripts` (last three, select, change mode, retransform), `InMemoryTranscriptStore`.
  - Diagnostics: typed events with no free-text field, `DiagnosticsJson`, `MemoryDiagnostics`.
  - Targets: `TargetEvaluator` (reason codes), `PasswordGuard`, data-driven `AppProfile` catalog (Notepad, Word, Outlook, Edge/Chrome, VS Code/Electron, Windows Terminal, Git Bash/mintty, elevated; JSON load/save), `StrategySelector`.
  - Clipboard: `ClipboardPolicyDecider` (KeepDictatedText, PreservePreviousText, CopyOnly; never overwrites image/files/rich in Preserve mode; restore only after confirmed insert and unchanged sequence number, never by fixed delay).
  - `InsertionPipeline`: shared by the coordinator and the insert-again use case.
- `src/HighTemplar.Application`: use cases (`StartStop`, `HoldStart`, `HoldStop`, `SelectRecent` incl. slots 1 to 3, `ChangeMode`, `Retransform`, `CopyTranscript`, `InsertTranscript`) and `AddHighTemplarCore(IServiceCollection, DictationOptions?)`.
- `src/HighTemplar.Persistence` (net8.0-windows): DPAPI `ProtectedTranscriptStore` and `ProtectedSettingsStore` at `%LOCALAPPDATA%\HighTemplar2\` (root injectable), `PrototypeMigrator` (read-only; API key only with `includeApiKey: true`), `JsonLinesDiagnosticsWriter`.
- `src/HighTemplar.Providers` (net8.0, extra project, keeps HttpClient out of Engine): `GroqTranscriptionProvider` (whisper-large-v3-turbo), `GroqTransformProvider` (openai/gpt-oss-20b), `OfflineWhisperProvider`.
- `tests/HighTemplar.Tests`: xUnit, 122 tests, all passing, deterministic (fakes, temp dirs, stub HttpMessageHandler). One DPAPI round trip uses a temp dir.

## Ported vs stubbed

- Ported: Groq transcription and transform (prompts, models, timeouts, error classification), mode instructions, offline whisper process runner and 16 kHz resampler, prototype state read (settings, history, replacement preferences).
- Not exercised by tests: offline whisper process execution (needs binaries). Missing-files path is tested.
- Not ported on purpose: OpenAI provider switch, learning/preferences engine (only replacement prefs read by migration), MainWindow.cs, UI.
- Prototype defects fixed by design: no fixed-delay clipboard restore, raw kept on transform failure, punctuation-only takes never inserted, hard cut at silence.

## Interfaces for Phase 4 (HighTemplar.Windows)

- `IAudioCapture` (frames carry `IsSpeech` and `NoiseFloor`; capture side runs the activity detector from `Microphone.cs`; must not drop frames while the consumer is busy; `ReadFramesAsync` completes after `StopAsync`).
- `ITargetTracker.CaptureAsync` returns `TargetSnapshot` (HWND, PID, process, control id, exists, elevated-above-us, protected field, HT window, editable, capabilities). Should return the last external target when a High Templar surface is frontmost, else insert-again reports HighTemplarTookFocus.
- `IInsertionService.InsertAsync(InsertionRequest)`: the pipeline has already put text on the clipboard for paste strategies; only report `Confirmed` when text is observed in the target.
- `IClipboardService` (capture kind and sequence number, set text with exclude-from-history, restore text, clear, sequence number).
- Also to implement or wire: `ITranscriptStore` (Persistence provides it), `IDiagnostics` (Persistence provides it).

## Notes and limits

- Hands-free hard-limit overlap can transcribe a few words twice at a forced boundary. A dedupe step is not built.
- Failed-transcription audio is not retained (privacy); the take is lost, the reason is reported.
- Windows clipboard history may still capture dictated text under KeepDictatedText (documented limitation).
- No live mic, keys, clipboard or keystroke testing was done (Phase 7).
