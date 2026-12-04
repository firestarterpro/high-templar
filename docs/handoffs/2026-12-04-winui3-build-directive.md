# High Templar 2.0: WinUI 3 build directive

Date: 2026-12-04
Status: approved product direction; implementation not started
Prototype baseline: `main` at `f864245`

## Owner decisions

- Rebuild High Templar: Psionic Storm as a native WinUI 3 application.
- Build the functional product completely before visual-specialist work.
- Use Fable only after the native product functions, for bounded visual design and interaction refinement authorized by the owner through the Claude Project.
- Research and engineering decisions belong to the architecture/build phase, not to Fable.
- Treat the current WinForms + WebView2 app as a proof-of-concept and behavior reference, not the target shell.
- Include Logi Cool J and the Logitech MX Creative Console as a first-class High Templar control surface.

## Operating model

High Templar 2.0 has three native surfaces:

1. **Command Center**: transcript workspace, modes, history, settings, diagnostics and logs.
2. **Storm HUD**: passive, non-activating recording and status feedback.
3. **Invocation Palette**: quick mode, transcript and insertion controls.

The implementation should use a native WinUI 3 presentation layer, a framework-independent C# engine/application layer, and an isolated Windows integration layer.

Suggested solution boundaries:

- `HighTemplar.WinUI`
- `HighTemplar.Application`
- `HighTemplar.Engine`
- `HighTemplar.Windows`
- `HighTemplar.Persistence`
- `HighTemplar.Tests`

Use MVVM Toolkit and dependency injection. Do not copy the prototype `MainWindow.cs` into the new shell. Extract and verify useful behavior behind interfaces.

## Functional priorities

### Dictation pipeline

Use one explicit state machine for all recording styles:

`Idle -> Arming -> Listening -> Segmenting -> Transcribing -> Transforming -> Inserting -> Completed/Failed`

Support:

- tap to start/stop;
- hold-to-talk;
- hands-free sessions;
- one capture device for the session;
- voice activity detection that ignores startup sounds;
- raw transcript durability before transformation or insertion;
- raw fallback when transformation fails;
- retry policy for transient provider failures;
- per-take diagnostic traces without transcript or audio content.

### Destination and insertion

Build destination tracking and insertion as dedicated services, not window code.

Requirements:

- record the intended target window/application at dictation start;
- keep passive High Templar surfaces from taking focus;
- never paste into password/protected fields;
- select insertion strategy by capability and per-app profile;
- support UI Automation where a writable control permits it;
- support clipboard + paste keys where appropriate;
- explain elevated/UIPI and unsupported-target blockers;
- never claim success only because input was queued;
- preserve raw/transformed text when insertion fails;
- use explicit clipboard policies rather than destructive implicit restore behavior;
- support app profiles for normal editors, browsers, Office apps, VS Code/Electron, Windows Terminal and terminals that do not use Ctrl+V.

### Transcript recovery and history

- Keep at least the last three transcripts available to the control surfaces.
- Store raw and transformed versions separately.
- Allow selecting a recent transcript, changing its mode, retransformation, copying and inserting it again.
- A provider, transformation or insertion failure must not lose a transcript.
- Keep personal runtime data outside GitHub and protect sensitive local state.

## Logi Cool J integration

The MX Creative Console is a first-class peer surface, not a keyboard-shortcut afterthought.

### Required controls

- **Mode control**: rotate/select among High Templar modes; show the current mode on available device feedback surfaces.
- **Paste/insert control**: insert the current transcript using High Templar's insertion service, not by issuing an unverified blind Ctrl+V.
- **Recent transcript selector**: expose the last three transcripts as three selectable slots.
- **Recent transcript actions**: for the selected slot, copy, paste/insert, change mode and retransform.
- **Record control**: tap start/stop and optional hold-to-talk behavior.
- **Status feedback**: idle, listening, processing, transformed, inserted and failed states.
- **Open High Templar**: open the Command Center at the active transcript.
- **Open logs**: deep-link to High Templar diagnostics/logs for additional detail.

### Integration contract

High Templar owns dictation state, transcripts, transformations, insertion and diagnostics. Logi Cool J owns device input/output and profile mapping.

The projects should communicate through a small versioned local IPC contract rather than simulated keystrokes or shared mutable files. The implementation team must choose and document the Windows-local transport after a short spike. Candidate transports may include named pipes or local app-service/protocol mechanisms, but the choice must be evidence-based.

Minimum command/event vocabulary:

Commands:

- `record.toggle`
- `record.hold.start`
- `record.hold.stop`
- `mode.list`
- `mode.select`
- `transcript.recent.list` with maximum 3
- `transcript.select`
- `transcript.transform`
- `transcript.copy`
- `transcript.insert`
- `app.open`
- `logs.open`

Events/state:

- current dictation state;
- current mode;
- active transcript identifier;
- three recent transcript summaries with no transcript text in logs;
- last insertion result and reason code;
- service availability and contract version.

Do not put API keys, transcript text, audio or protected local state in the Logi Cool J repository, IPC logs or commit history.

## Build sequence

### Phase 0: preserve and reconcile

- Keep `main` at `f864245` as the prototype baseline.
- Reconcile local uncommitted changes before implementation.
- Preserve the completed reliability review in the project handoff.
- Discard the unbuilt `--focus-watch` probe only after confirming its exact diff; do not commit it to production.

### Phase 1: solution foundation

- Create the WinUI 3 solution and project boundaries.
- Add DI, MVVM Toolkit, structured state and test projects.
- Define domain models, state machine and service interfaces.
- Add state migration from the current protected `state.dat` or explicitly preserve legacy state until migration is verified.

### Phase 2: engine extraction

- Extract providers, microphone capture, offline Whisper, transformation modes, history and protected persistence.
- Replace duplicate one-shot/session flows with one coordinator.
- Add raw transcript fallback and transient retry behavior.

### Phase 3: Windows reliability

- Build target tracking, non-activating HUD behavior, insertion strategies, clipboard policy, hotkey configuration and per-app profiles.
- Add deterministic probes that require no transcript/audio retention.
- Validate against the declared compatibility matrix.

### Phase 4: native functional UI

- Build plain but complete WinUI 3 Command Center, Storm HUD and Invocation Palette.
- Function and accessibility take precedence over final art.
- Include transcript recovery, last-three history, mode controls, settings, diagnostics and logs.

### Phase 5: Logi Cool J bridge

- Finalize and version the IPC contract.
- Implement the High Templar endpoint and Logi Cool J adapter.
- Map mode, record, paste/insert, last-three transcript actions, open-app and open-logs controls.
- Verify disconnect/reconnect and version-mismatch behavior.

### Phase 6: end-to-end acceptance

Test once at the completed build checkpoint, including:

- Notepad;
- Word and Outlook compose;
- Edge/Chrome editable fields;
- VS Code/Electron;
- Windows Terminal;
- at least one terminal where Ctrl+V is inappropriate;
- elevated-target failure reporting;
- password/protected-field refusal;
- offline and cloud transcription;
- transformation failure raw fallback;
- last-three transcript recovery;
- Logi Cool J mode and transcript controls;
- Start Menu launch and installed app lifecycle.

### Phase 7: Fable design pass

Only after functional acceptance:

- Give Fable the working native app, approved information architecture, WinUI constraints, accessibility requirements and Psionic Storm identity.
- Ask Fable for visual direction, motion language, component styling, HUD treatment and interaction refinement.
- Fable must not replace the proven application architecture or Windows-integration decisions.
- The owner authorizes the Fable session through the Claude Project when ready.

### Phase 8: native design implementation and release

- Translate the approved Fable direction into native WinUI/XAML resources, controls, visual states and motion.
- Re-run accessibility, compatibility and end-to-end acceptance once.
- Replace the installed prototype only after final owner acceptance.

## Research routing

- Use ChatGPT/Copilot for architecture synthesis and repository-grounded planning.
- Use Perplexity for bounded source discovery when useful, with findings verified against primary documentation.
- Use coding agents for implementation and deterministic testing.
- Use Fable last, for design and interaction specialization only.

## Git and safety

- Work on feature branches and update GitHub once per implementation session/stopping point.
- Keep automatic workflows disabled; test locally once at the completed checkpoint.
- Never commit secrets, transcripts, captured audio or personal runtime state.
- Do not edit generated `bin/` content.
- Send cleanup to the Recycle Bin, never permanent deletion.
- Preserve a dated implementation handoff explaining decisions, evidence, remaining risks and the next verified state.

## Immediate next action

Create a build-agent implementation brief from this directive. The implementation agent must first reconcile the local working tree and index freshness, then produce a bounded architecture plan and compatibility contract before changing production code. Fable is not part of this phase.
