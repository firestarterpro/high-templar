# High Templar 2.0: Phase 2 handoff, architecture map and acceptance criteria

Date: 2026-12-04
Branch: `feature/winui3-2-0` (from `origin/main` 0a2a1a7)
Status: Phase 1 (reconcile) complete. Phase 2 (architecture and criteria) complete as documented here. No production code changed yet.

## Phase 1 reconciliation (evidence)

- Local `main` was one commit behind `origin/main`. `main` was not moved. Work is on `feature/winui3-2-0`.
- Uncommitted and kept as-is:
  - `HANDOFF-2026-12-04.md`: reliability-review additions. Preserve. Commit only when the owner accepts the review text.
  - `PasteProbe.cs` and `Program.cs`: the unbuilt `--focus-watch` probe. Not production. Not committed. Reference only.
- Untracked and never committed: `Recycle Bin/` (holds a built `HighTemplar.exe`, offline and portable copies). Left in place.
- Toolchain: .NET SDK 8.0.428 present. NuGet (api.nuget.org) reachable. WinUI 3 project templates NOT installed. Windows App SDK packages must be referenced directly in the csproj.
- Repo intelligence: project id `proj-high-templar`. Scan and analyze completed. Task searches returned the directive, the 2026-12-04 reliability handoff, and the prototype sources (`PasteProbe.cs`, `MainWindow.cs` references).

## Prototype evidence to carry forward (behavior, not architecture)

Proven in the WinForms + WebView2 prototype (reference only):
- Dictation: WinMM PCM capture, Groq Whisper (transcription), GPT OSS 20B (transformation). Models chosen in `Groq.cs`.
- Eight transformation modes; learning and preferences; DPAPI-protected local state.
- Target check through UI Automation; conservative paste; clipboard restore.
- Known defects from the 2026-12-04 review (must be fixed, not carried):
  - Clipboard restored after a fixed 700 ms delay.
  - Dictated text visible to Windows clipboard history.
  - Failed mode rewrite skips paste and the raw transcript is lost.
  - Punctuation-only takes still pasted.
  - Hard-end cut can split a word.

## Architecture map (target)

| Project | Responsibility | Must not own |
|---|---|---|
| `HighTemplar.WinUI` | Command Center, Storm HUD, Invocation Palette views and view models (MVVM Toolkit), DI composition root | capture, providers, transforms, target tracking, clipboard, injection, persistence, history, diagnostic policy |
| `HighTemplar.Application` | Use cases: start/stop/hold, retransform, insert, select recent transcript, mode change | Windows API calls |
| `HighTemplar.Engine` | Framework-independent: dictation state machine (Idle → Arming → Listening → Segmenting → Transcribing → Transforming → Inserting → Completed/Failed), segmentation, retry policy, transcript model (raw and transformed kept separately), modes | UI, Win32 |
| `HighTemplar.Windows` | Audio capture (WASAPI/WinMM), global hotkeys, destination tracking (UIA, window/process/integrity), insertion strategies, clipboard policy, HUD window style (non-activating) | business rules |
| `HighTemplar.Persistence` | DPAPI-protected state, explicit migration from prototype state, history store, diagnostics writer (privacy-safe) | UI |
| `HighTemplar.Tests` | Deterministic tests for Engine, Application, Persistence, insertion-policy logic, IPC version negotiation | live hardware, live keys |

Rules that apply to every project:
- Typed results with stable reason codes (enums), plus a readable message. No ambiguous status strings.
- `CancellationToken` on every long operation.
- Provider and Windows services behind interfaces so Engine and Application are testable with doubles.
- Do not copy the prototype `MainWindow.cs` into any project.

## Dictation pipeline (single coordinator)

One coordinator and one state machine serve tap, hold-to-talk, and hands-free. No separate one-shot and continuous code paths.

Decision points:
- Segmentation: speech-aware with overlap or buffering so no speech is dropped. Startup sound excluded. Hard limit must cut on silence, not mid-word.
- Idle stop: ends an inactive hands-free session (tested with a clock, not by hand).
- Raw transcript is persisted before any transform or insert.

## Transcript durability and insertion (summary of required behavior)

- Preferences: insert transformed; insert raw when transform fails; hold for review; copy only.
- Empty or punctuation-only takes are never inserted.
- Last three transcripts available to all surfaces: select, view, copy, insert again, change mode, retransform, open in Command Center.
- Insertion strategies chosen by target capability and app profile: UIA value write (only where safe), clipboard plus paste (compatible targets), terminal behavior (Ctrl+V avoided where inappropriate), copy-only, manual.
- Never paste into password or protected fields. Never claim success from "input queued" alone. Report UIPI and elevation limits.
- Clipboard policies: keep dictated text (default), restore previous text only when safe, copy only. Never silently destroy images, files, or rich formats.

## Logi Cool J integration (decision deferred to Phase 6 spike)

- Local-only, versioned IPC. Candidates to compare in the spike: named pipes; a local activation or protocol mechanism.
- Commands: record.toggle, record.hold.start, record.hold.stop, mode.list, mode.select, transcript.recent.list (max 3), transcript.select, transcript.transform, transcript.copy, transcript.insert, app.open, logs.open.
- Context for the spike (from the coordinator): Logi Cool J v3 is installed at `%LOCALAPPDATA%\LogiCoolJ\app`. Stop mode is owner-verified (c903821). Back routing (5546bf0) after Lift sleep or reconnect is NOT yet proven. Experience Lab branch `experiment/experience-lab-waves` shows a working Keypad and Dialpad adapter pattern with auto-reconnect. Never stop Logitech processes (logioptionsplus, the agent, LogiPluginService) from build or test steps.

## Acceptance criteria (testable, per phase)

Automated (Phase 3 to 6, run once at the checkpoint):
- State machine transitions, cancellation, segmentation, raw-transcript durability, transform-failure fallback, retry classification, last-three behavior, mode change and retransform, destination reason codes, password-field refusal, strategy selection, clipboard policy, IPC version negotiation, reconnect, privacy-safe diagnostics (no transcript, audio, key, or clipboard text in logs).

Live (Phase 7, each needs owner authorization before the step runs):
- The full acceptance matrix from the directive (Notepad, Word, Outlook, Edge, Chrome, VS Code, Windows Terminal, Git Bash or PuTTY, elevated target, password refusal, offline and cloud transcription, failure recovery, last-three actions, tap, hold, hands-free idle stop, HUD focus, Logi Cool J mappings, Start Menu launch, single-instance reveal, restart with state preserved).
- Unsupported targets recorded honestly. No universal insertion claim.

## Expected stopping point

Installed functional build replacing the Start Menu entry (display name "High Templar: Psionic Storm", shortcut "High Templar - Psionic Storm") after live acceptance. Then the Fable handoff. Stop. Do not invoke Fable.

## Owner decisions taken on defaults

- Director model: this thread runs Haiku. Owner said to proceed; the owner may switch the thread to Opus with Ultracode later. No change made here.
- `--focus-watch` probe: kept uncommitted as reference.

## Next step (Phase 3)

Start in a fresh director thread if context is tight. Scope: create the solution skeleton (`HighTemplar.sln` with the six projects above), reference Windows App SDK packages directly, add the state machine and typed models to `HighTemplar.Engine`, and write the Engine tests. Do not touch `bin\` or `obj\`. Do not commit `Recycle Bin/`.
