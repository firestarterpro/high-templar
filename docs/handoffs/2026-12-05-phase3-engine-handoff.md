# High Templar 2.0: Phase 3 handoff (engine, persistence, tests)

Date: 2026-12-05
Branch: `feature/winui3-2-0` (draft PR 5). Phase 3 was built from the ready-made worker brief in `2026-12-04-director-handoff.md`, starting fresh.
Where it was built: the Claude cloud container (Linux, .NET SDK 8.0.134 from apt, NuGet reachable). Everything in Phase 3 targets plain `net8.0` with no Win32, so it builds and tests off Windows. Nothing here touched `PasteProbe.cs`, `Program.cs`, `HANDOFF-2026-12-04.md`, the installed app, or any Logitech process.

## Status

| Phase | State |
|---|---|
| 1 Reconcile, 2 Architecture | 🟢 done |
| 3 Engine, state machine, persistence, tests | 🟢 done: 151 automated tests pass (run once at the end of the phase) |
| 4 Windows services | 🔴 next |
| 5 WinUI 3 surfaces, 6 Logi Cool J IPC, 7 Acceptance, 8 Install and stop | 🔴 pending |

## Layout added

- `HighTemplar.sln` (root): `src/HighTemplar.Engine`, `src/HighTemplar.Application`, `src/HighTemplar.Persistence`, `tests/HighTemplar.Tests`. The prototype `HighTemplar.csproj` is deliberately not in the solution and still builds on its own; it now has `<Compile Remove="src/**;tests/**" />` so the new code is not pulled into it. **Unverified:** the prototype needs the Windows desktop SDK, which the cloud container lacks, so rebuild it once on Windows.
- `Directory.Build.props` sets net8.0, nullable and implicit usings for every project except the prototype.
- `.gitignore` now ignores `Recycle Bin/`.
- `HighTemplar.Windows` and `HighTemplar.WinUI` are intentionally not created yet (Phases 4 and 5).

## What each project contains

**Engine** (no Win32, no UI)
- `DictationStateMachine`: Idle, Arming, Listening, Segmenting, Transcribing, Transforming, Inserting, Completed/Failed. Invalid moves throw `InvalidTransitionException`. Completed and Failed stay visible until the next start; cancel and no-speech return to Idle.
- `DictationCoordinator`: one coordinator for `RecordingStyle.Tap`, `Hold` and `HandsFree`. The capture loop feeds the segmenter while a separate loop processes finished segments, so speech spoken during transcription is queued, not dropped. Order per take: transcribe, **store raw**, optional rewrite, verify destination, insert.
- `SpeechSegmenter` (pure, frame-counted): startup-sound exclusion (400 ms), pause cut with a short silence tail, noise-adaptive pause (prototype formula), pre-roll of quiet audio, hard limit cut at the latest quiet frame, forced cut with overlap only after a grace period. `IdleMonitor` ends inactive sessions on an injectable `IClock`. Prototype clamps are kept.
- `RetryPolicy`: bounded (3 attempts), classified, backoff and `Retry-After` honored and capped, cancellation never swallowed.
- Models: `Transcript` (raw and transformed separate), `ReasonCode` (includes the eight distinct target reasons), `InsertPreference`, `ClipboardPolicy`, `TakeOutcome`, `InsertionOutcome` (`Unconfirmed` is never reported as success).
- `TargetEvaluator` maps captured versus observed destination to the eight reasons. `InsertionPlanner`, data-driven `AppProfiles` and `ClipboardPolicies` are pure and tested: protected fields are refused under every policy, terminals never get Ctrl+V, UIA value writes need both a profile opt-in and capability, elevated and unsupported targets degrade to copy-only with their own reason, previous-clipboard restore only after confirmed insertion and never over rich content.
- `RecentTranscripts`: the last-three window with slot select. `PreferenceBook` and `ModeSelector`: port of the prototype's learning and auto-mode rules.
- `DiagnosticEvent`: typed, no string or collection member (a test enforces it). Carries take and session ids, state, provider, retry count, strategy, outcomes, reason, clipboard reason, target class, and `LogiCommandId` for Phase 6.

**Application**
- `DictationService` (toggle, hold start and stop, hands-free, cancel, mode list and select) and `TranscriptUseCases` (select slot, assign mode, retransform, copy, insert again, with stable failure reasons). Hotkeys, the palette and Logi Cool J should call only these.
- Providers behind the Engine interfaces: `GroqTranscriptionProvider` (whisper-large-v3-turbo), `GroqTransformProvider` (openai/gpt-oss-20b), `OfflineWhisperProvider` (whisper.cpp via `IProcessRunner`, clear `OfflineEngineMissing` reason), `RoutingTranscriptionProvider`. The prototype's OpenAI path was **not** ported (paid service).
- `AddHighTemplarApplication(...)`.

**Persistence**
- `ProtectedFile` (atomic write, DPAPI CurrentUser through `IBlobProtector`), `ProtectedSettingsStore`, `ProtectedTranscriptStore` (48 h retention, newest three always kept), `JsonLinesDiagnostics` (daily and size rotation, never throws into dictation, never deletes), `PrototypeStateMigrator`, `AddHighTemplarPersistence(...)`. State root is `%LOCALAPPDATA%\HighTemplar2\`.

## Interfaces Phase 4 must implement (all in `HighTemplar.Engine`)

| Interface | Contract |
|---|---|
| `IAudioSource` / `IAudioCapture` | One capture device per session. `FramesAsync` yields 100 ms mono 16-bit PCM `AudioFrame`s until cancelled; throw `AudioException(reason)` on device loss. Prefer a start cue that finishes inside the 400 ms exclusion window. |
| `ITargetService` | `CaptureAsync` at dictation start; `ObserveAsync(captured)` returns current evidence (window exists, handle, process id, control key, elevated, protected field, High Templar focus, user override, supported). |
| `IInsertionService` | `InsertAsync` must obey `InsertionPlanner.Plan` and `ClipboardPolicies.Decide`, return `Confirmed` only with evidence, `Unconfirmed` otherwise; `CopyAsync` issues no input. |
| Hotkeys (no interface yet) | Call `DictationService.ToggleAsync`, `HoldStartAsync`, `HoldStopAsync`. |

The host must also register `ISettingsSource`, `IProviderSettings` and `ISettingsWriter`; `AddHighTemplarPersistence` does that with `ProtectedSettingsStore`.

## Migration behavior (needs the owner's awareness)

- Read-only: the prototype's `%LOCALAPPDATA%\High Templar\state.dat` is opened for reading only (verified by test: bytes and timestamp unchanged). A marker file records counts only; a second run is a no-op and existing 2.0 state is never overwritten. Undo is deleting `%LOCALAPPDATA%\HighTemplar2\` (to the Recycle Bin).
- **The Groq API key moves into the new protected 2.0 store.** The OpenAI key and settings are dropped.
- **Assumption:** the prototype's `Continuous` flag maps to `RecordingStyle.HandsFree`, otherwise Tap. I did not read how `MainWindow.cs` uses it; confirm in Phase 4 or 5.
- Punctuation-only history entries are skipped. History older than 48 h was already purged by the prototype.

## Known gaps and risks

- No live behavior was exercised (no microphone, keys, clipboard, UIA, Windows). Those are Phase 4 and Phase 7.
- `JsonLinesDiagnostics` does not delete old logs, to honor the Recycle Bin rule; a Command Center action should move old logs to the Recycle Bin later.
- A forced hard-limit cut can repeat up to 400 ms of audio at the join (only when speech never pauses for 20 s); Phase 5 may want a duplicate-word trim.
- Insert-again from a control surface captures the current foreground destination at call time, so the palette must not be the foreground window when it calls it.
- IPC version negotiation and Logi Cool J reconnect tests belong to Phase 6; `LogiCommandId` is already in the diagnostics event.

## Evidence

`dotnet test tests/HighTemplar.Tests`: 151 passed, 0 failed (one cloud run, after fixing two issues the tests found: pause segments carried seconds of trailing silence, and a hard-limit cut repeated a spoken frame in the next segment). `dotnet build-server shutdown` was run afterwards.

## Next step

Phase 4: create `src/HighTemplar.Windows` (WASAPI or WinMM capture, global hotkeys, destination tracking with UIA and integrity level, insertion strategies, clipboard service, non-activating HUD window style) implementing the interfaces above, in its own worktree branch with early commits. Phase 6 fact gathering (Logi Cool J) can run alongside and still has not started.
