# Owner build directive (full text, as given 2026-12-04)

Source: the owner's message that started the High Templar 2.0 build thread (2026-12-04, 23:35 UTC). Copied here verbatim in content so a new project can start cold. The shorter in-repo summary is `2026-12-04-winui3-build-directive.md`. Where the two differ, this full text is the owner's instruction.

---

BUILD DIRECTIVE: High Templar 2.0 Functional WinUI 3 Rebuild

## Mission

You are the primary implementation agent for High Templar: Psionic Storm 2.0.
Use fresh threads for each task using haiku and sonnet as appropriate.
Build the complete functional product as a native WinUI 3 Windows application. Carry forward the capabilities proven by the existing prototype, rebuild the architecture around them, integrate Logi Cool J / MX Creative Console controls, verify the completed system in real use, and install the accepted build over the existing Start Menu version.
This is a functional-first rebuild, not a prototype-polish pass and not the final visual-design phase.

## Build philosophy

The existing WinForms + WebView2 application did its job: it proved the core High Templar concept and exposed where the architecture needs to become stronger.
Treat it as evidence and a source of proven behavior, not as the architecture that 2.0 must preserve.
Keep what has demonstrated value:

- dictation and transcription;
- cloud and offline transcription paths;
- transformation modes;
- learning and preferences;
- protected local state;
- history and transcript recovery concepts;
- global control;
- target-aware insertion;
- diagnostics learned from the prototype;
- the Psionic Storm product identity.

Rebuild what prevents those capabilities from becoming a reliable daily-use Windows tool.

## Product model

High Templar 2.0 is the dictation and text-intelligence engine.
Its native Windows experience consists of:

- Command Center for transcripts, modes, history, settings, compatibility and diagnostics;
- Storm HUD for passive recording and processing feedback without stealing focus;
- Invocation Palette for fast mode, transcript and insertion controls.

Logi Cool J is a first-class physical control surface for that engine.
The MX Creative Console should be able to control recording, change modes, select the last three transcripts, retransform them, copy or insert them, open the active transcript in High Templar, and jump directly to High Templar diagnostics when deeper inspection is needed.
High Templar owns the intelligence and runtime state. Logi Cool J owns the hardware interaction.

## Implementation boundary

Complete the functional product before final visual specialization.
Your stopping point is a working High Templar 2.0 with:

- native WinUI 3 architecture;
- reliable recording and transcript recovery;
- explicit target and insertion handling;
- functional Command Center, Storm HUD and Invocation Palette;
- last-three transcript workflow;
- protected persistence;
- compatibility diagnostics;
- Logi Cool J integration;
- completed functional acceptance;
- installed Start Menu build.

Then stop.
Do not invoke Fable and do not begin the final aesthetic redesign.
After functional acceptance, the owner will authorize Fable through the Claude Project to specialize in visual design, motion, component treatment and interaction refinement against the working product.
Engineering determines what High Templar can reliably do.
Fable determines how the finished product should best express it.

## 1. Authoritative sources

Begin by reading only the material needed for this task:

1. C:\Templar Archives\Forge\High Templar\AGENTS.md
2. Imported guidance from: C:\Templar Archives\Cybernetics Core\stacks-attacks\AGENTS.md
3. Build directive: docs/handoffs/2026-12-04-winui3-build-directive.md
4. Reliability evidence: HANDOFF-2026-12-04.md
5. Relevant project source files identified through the shared repository-intelligence workflow
6. Logi Cool J rules and relevant integration surfaces only after reaching the integration phase

Repositories:

- High Templar: C:\Templar Archives\Forge\High Templar
- High Templar remote: firestarterpro/high-templar
- Logi Cool J: C:\Templar Archives\Forge\Logi.Cool.J
- Logi Cool J public remote: firestarterpro/logi-cool-j
- Logi Cool J private owner/configuration half: firestarterpro/logi-cool-j-private
- Shared stack: C:\Templar Archives\Cybernetics Core\stacks-attacks

The approved remote High Templar starting point is main at or after the merged WinUI directive commit 0a2a1a7.
Do not treat historical handoffs as current implementation instructions when they conflict with the new directive.

## 2. Required first action: reconcile, do not overwrite

Before changing production code:

1. Run the required repository-intelligence status and task-specific searches for: WinUI 3 rebuild; dictation state machine; target tracking and insertion; transcript recovery; Logi Cool J mode and transcript controls.
2. Compare: current local branch and HEAD; remote main; git status --short; indexed commit.
3. Identify all local uncommitted changes.
4. Preserve the completed reliability-review additions in HANDOFF-2026-12-04.md.
5. Inspect the unbuilt --focus-watch changes in PasteProbe.cs and Program.cs.
6. Exclude the --focus-watch diagnostic from production unless it contains a uniquely useful, safe component. The review says the probe cannot reproduce the actual symptom because nobody speaks during it.
7. Do not discard unrelated owner work.
8. Do not pull, reset, clean, stash, overwrite, recycle, commit, or merge ambiguous changes until their provenance is understood.
9. Never edit generated files under bin\ or obj\.

If the working tree cannot be reconciled safely from available evidence, stop and present one focused owner decision containing: exact files involved; likely provenance; preservation options; your recommended option; consequence of each choice.
Do not ask routine implementation questions that the directive already answers.

## 3. Locked product decisions

These decisions are final for this build:

- Native WinUI 3 presentation.
- Functional build before final visual design.
- Fable is not used during this implementation phase.
- Fable will be authorized later by the owner through the Claude Project.
- The current WinForms + WebView2 app is a behavior reference and rollback checkpoint, not the new shell.
- High Templar must retain its Psionic Storm identity, but final visual styling is deferred.
- Logi Cool J and the Logitech MX Creative Console are first-class High Templar control surfaces.
- The old application must remain recoverable through Git history until 2.0 is accepted.
- Test the integrated build once at the end, not after every small edit.
- Update GitHub once per meaningful session or stopping point, not after each file.
- Automatic GitHub workflows must remain disabled/manual.
- Never commit secrets, transcripts, audio, private runtime state, generated output, or the project-root Recycle Bin directory.

## 4. Scope boundary

Authorized to implement: the WinUI 3 solution and application shell; framework-independent engine/application services; Windows integration services; protected persistence and migration; dictation session state machine; continuous audio capture and segmentation; transcription providers; transformations and modes; transcript recovery and history; destination tracking; insertion strategies; clipboard policies; configurable hotkeys; native Command Center; passive Storm HUD; Invocation Palette; diagnostics and logs; app compatibility profiles; Logi Cool J IPC endpoint and adapter; installation and Start Menu replacement; deterministic automated and real-use acceptance tests.

Not authorized to: begin the Fable design phase; redesign unrelated projects; add paid services or metered APIs; expose or commit credentials; record from the microphone or send real keystrokes without the owner's approval at the final live-test stage; make public releases or deployments; delete permanently; rewrite useful engine components solely for novelty; claim universal Windows insertion support; silently elevate the application; weaken password-field or protected-field safeguards; increase GitHub spending or enable automatic Actions.

## 5. Required solution architecture

Projects comparable to: HighTemplar.WinUI, HighTemplar.Application, HighTemplar.Engine, HighTemplar.Windows, HighTemplar.Persistence, HighTemplar.Tests.

Use: WinUI 3 and the current stable Windows App SDK appropriate to the installed development environment; .NET 8 or a newer compatible target only when migration is justified and verified; MVVM Toolkit; dependency injection; testable service interfaces; strongly typed state and result models; cancellation tokens for long-running work; structured reason codes rather than ambiguous status strings.

Do not copy the prototype's large MainWindow.cs into the new shell.
The presentation layer must not own: microphone capture; provider calls; transformation rules; target tracking; clipboard operations; input injection; persistence; transcript history; diagnostic policy.

## 6. Unified dictation pipeline

One coordinator and one explicit state machine for all recording styles:
Idle → Arming → Listening → Segmenting → Transcribing → Transforming → Inserting → Completed/Failed

Support: tap to start/stop; hold-to-talk; hands-free continuous sessions; cancellation; one capture device for the session; speech-aware segmentation; startup-sound exclusion; adaptive pause behavior; idle-stop behavior that actually ends inactive sessions; segment overlap or buffering that avoids dropped speech; hard-limit handling that does not deliberately cut words; clear recovery after provider, audio, transformation, target, or insertion failure.
Do not maintain separate one-shot and continuous implementations with diverging behavior.

## 7. Transcript durability and transformations

A successful transcription must become durable before any optional rewrite or insertion attempt.

- Preserve raw and transformed versions separately.
- A rewrite failure must not discard the raw transcript.
- Use bounded retries for transient provider errors.
- User preferences: insert transformed text; insert raw text when transformation fails; hold for review; copy only.
- Punctuation-only or empty takes must not be blindly inserted.
- A failed insertion must leave the transcript recoverable.
- Keep at least the last three transcripts available to every control surface.
- Each recent transcript can be: selected; viewed; copied; inserted again; assigned a different mode; retransformed; opened in the Command Center.
- Existing history and learning concepts may be migrated, but migration must be explicit, testable, and reversible through Git/state preservation.

## 8. Destination and insertion subsystem

Dedicated Windows services.

Target requirements:
- Capture the intended destination at dictation start.
- Track window handle, process identity, integrity/elevation conditions, and editable control evidence when available.
- Distinguish: destination window changed; editable control changed; destination closed; destination elevated; protected/password field; High Templar took focus; unsupported target; user intentionally selected another destination.
- Passive High Templar surfaces must not take focus.
- Clicking an interactive High Templar control must not lead to an unverified paste into the wrong application.
- Do not collapse multiple failure conditions into "Focus moved to another field."

Insertion requirements — strategy service selected by target capability and app profile. Candidates: writable UI Automation value insertion where safe and appropriate; clipboard plus paste input for compatible targets; target-specific terminal behavior; copy-only fallback; explicit manual insertion.
- Never paste into password or protected fields.
- Never claim success only because Windows accepted queued input.
- Detect and report UIPI/elevation limitations as accurately as available evidence permits.
- Preserve the transcript when success cannot be confirmed.
- Stable reason codes plus readable explanations.
- Per-application behavior small, data-driven, and maintainable.
- Profiles for: Notepad; Word; Outlook compose; Edge and Chrome editable fields; VS Code and Electron editors; Windows Terminal; Git Bash or comparable terminals where Ctrl+V is inappropriate; elevated applications.
- Do not hard-code product behavior throughout the UI.

## 9. Clipboard policy

Initial policies:
1. Keep dictated text — dictated text remains on the clipboard after insertion; safest recovery behavior.
2. Preserve previous text clipboard — restore previous supported text formats only when doing so is safe.
3. Copy only — do not issue insertion input.

- Never silently destroy images, copied files, or unsupported rich clipboard content.
- Explain when prior clipboard content cannot safely be restored.
- Do not assume a fixed delay proves a target consumed the paste.
- Document limitations involving Windows clipboard history.
- A failed insertion must leave usable text available through transcript recovery or clipboard fallback.

## 10. Native functional surfaces

Command Center must include: current session state; active target and compatibility state; current mode; raw transcript; transformed transcript; last three transcripts; copy, insert, retry and retransform actions; history; provider and microphone settings; configurable hotkey; recording-style settings; clipboard policy; app profiles; diagnostics and logs; clear failure explanations; linkable transcript/log destinations for Logi Cool J commands.

Storm HUD must be: small; native; passive; non-activating during normal display; clear at a glance; keyboard and screen-reader considerate; dismissible; capable of showing idle, arming, listening, processing, transformed, inserted, failed. It must not require transcript text to be stored in diagnostic logs.

Invocation Palette must provide quick access to: record toggle; hold-to-talk state; mode selection; last three transcripts; copy; insert; retransform; open Command Center; open logs.

Keep the initial styling complete and accessible but restrained. Do not spend the implementation phase reproducing Fable-grade decorative motion.

## 11. Logi Cool J integration

Treat the MX Creative Console as a peer interface.
High Templar owns: dictation state; transcript content; transformations; insertion; history; diagnostics; compatibility decisions.
Logi Cool J owns: device inputs; device feedback; keypad/dial mappings; profile presentation; reconnection handling.

Implement a small, versioned, local-only IPC contract. Do not use shared mutable files or blind simulated shortcuts as the primary integration.
Perform a bounded transport spike before implementation. Compare realistic Windows-local methods, including named pipes and suitable local activation/protocol mechanisms. Choose based on: support for request/response and state events; reconnect behavior; version negotiation; security boundary; implementation complexity; compatibility with both existing projects; no transcript leakage into logs. Document the decision.

Required commands: record.toggle; record.hold.start; record.hold.stop; mode.list; mode.select; transcript.recent.list (maximum of three); transcript.select; transcript.transform; transcript.copy; transcript.insert; app.open; logs.open.

Required state/events: service availability; contract version; current dictation state; current mode; active transcript identifier; last three transcript summaries; active transcript selection; last insertion result; structured failure reason; connection/version mismatch.

Console mappings for: selecting/changing modes; start/stop recording; optional hold-to-talk; selecting transcript slots 1–3; changing the selected transcript's mode; retransformation; copy; insert; open High Templar at the selected transcript; open High Templar logs; visible status feedback where the device supports it.

Do not place transcript text, API keys, audio, or protected state in either repository's logs or commit history.
Respect Logi Cool J's existing public/private separation. Do not expose private profile or hardware evidence through the public repository.

## 12. Diagnostics

Structured, privacy-safe diagnostics for each take.
Capture: take/session identifier; timestamps and durations; state transitions; target process and capability class; selected insertion strategy; provider name; retry count; transformation result category; insertion result; structured failure reason; clipboard policy result; Logi Cool J command correlation when applicable.
Do not capture: transcript text; audio; API keys; clipboard contents; private user content.
The user must be able to open logs from both High Templar and Logi Cool J.

## 13. Packaging and installation

- Retain protected user state or migrate it safely.
- Preserve the existing prototype until acceptance.
- Install the accepted functional build.
- Update the existing Start Menu entry rather than creating duplicate entries.
- Display name: High Templar: Psionic Storm
- Filesystem-safe shortcut name: High Templar - Psionic Storm
- Preserve the existing application icon unless a functional WinUI packaging requirement demands conversion.
- Single-instance behavior; opening a second instance should reveal the Command Center without disturbing an active destination unnecessarily.
- Do not publish publicly.
- Do not replace the current installed app until final acceptance succeeds.

## 14. Test strategy

Develop automated tests while implementing, but execute the full integrated validation once at the completed checkpoint.
Before any test involving live microphone capture, simulated keys, clipboard mutation, opening external applications, elevated targets, or Logi Cool J hardware interaction: show one bounded test notice describing what will happen and obtain owner authorization.

Required automated coverage: state transitions; cancellation; segmentation; raw transcript durability; transformation failure fallback; provider retry classification; transcript last-three behavior; mode changes and retransformation; destination reason codes; password-field refusal; insertion strategy selection; clipboard policies; IPC version negotiation; Logi Cool J reconnect behavior; privacy-safe diagnostics.

Required completed-build acceptance matrix: Notepad; Word; Outlook compose; Edge editable field; Chrome editable field, if installed; VS Code or equivalent Electron editor; Windows Terminal; Git Bash, PuTTY, or another target where Ctrl+V is inappropriate; elevated-target limitation; password/protected-field refusal; offline transcription; configured cloud transcription; transformation failure with raw fallback; failed insertion transcript recovery; last-three transcript actions; tap recording; hold-to-talk; hands-free session and real idle stop; passive HUD focus behavior; Logi Cool J mode selection; Logi Cool J transcript-slot selection; Logi Cool J retransform/copy/insert; Logi Cool J open-app and open-logs; Start Menu launch; single-instance reveal; installed application restart with state preserved.

Do not claim a target works unless tested evidence supports it. Record unsupported or conditional targets honestly.

## 15. Git workflow

- Work on feature branches.
- Update GitHub once per meaningful implementation session or stopping point.
- Use GitHub for history, checkpointing and rollback.
- Keep workflows manual.
- Run tests locally at the completed checkpoint.
- Open and merge routine PRs after completed local checks, then report them.
- Do not merge changes involving secrets, destructive data operations, or unresolved owner decisions.
- Preserve a dated handoff explaining: decisions; implementation boundaries; evidence; tested behavior; unsupported targets; remaining risks; next step.
- Update the High Templar project record and Stacks Attacks authoritative fact only when the verified state changes.
- Update the Logi Cool J record only when that integration is actually implemented and verified.

## 16. Stop conditions

Stop and ask one focused question only if: local changes cannot be reconciled safely; a migration could destroy protected user state; required tooling is unavailable and alternatives materially change the product; a paid service or metered API would be required; hardware behavior contradicts the integration contract; the owner must authorize microphone, keystroke, clipboard, external-app, or elevated testing; a security decision has multiple materially different consequences.

Do not stop for: ordinary class naming; folder organization; reversible implementation details; routine NuGet selection; normal compile errors; test-double design; routine PR creation or merging after authorized checks.

## 17. Progress reporting

At the start, report: resolved local and remote state; preserved/discarded local changes; planned feature branch; architecture map; testable acceptance criteria; expected stopping point.
During implementation, report only meaningful phase transitions: 🟢 completed, 🟡 current, 🔴 pending, ⚠️ blocked.
Do not flood the owner with file-by-file narration.

## 18. Final deliverable

The final functional-build report must include:

1. Exact branch, commit and merged PRs.
2. Installed executable/package location.
3. Start Menu shortcut details.
4. Solution/project structure.
5. Preserved prototype components.
6. Replaced prototype components.
7. State migration behavior.
8. Dictation modes and recording styles.
9. Insertion strategies and clipboard policies.
10. Compatibility matrix with evidence.
11. Last-three transcript behavior.
12. Logi Cool J mappings and IPC version.
13. Privacy-safe diagnostic location.
14. Automated and live test results.
15. Unsupported or conditional behavior.
16. Remaining known risks.
17. Files or components now obsolete and why.
18. What was kept versus sent to the Recycle Bin.
19. Confirmation that secrets, transcripts and audio were not committed.
20. A bounded handoff for the owner-authorized Fable design phase.

## 19. Mandatory stopping point

After the complete functional application and Logi Cool J integration pass acceptance: STOP.
Do not invoke Fable. Do not begin final visual redesign. Do not reinterpret the architecture. Do not add decorative scope.
Deliver the working functional build and the bounded Fable design handoff. Wait for the owner to authorize Fable through the Claude Project.
