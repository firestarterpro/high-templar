# High Templar 2.0: director handoff (stopping point after Phase 2)

Date: 2026-12-04 (written about 6 PM Central)
Written by: the first director thread, stopped by the owner ("wait stop", then "let it come to a stopping point, and build a handoff").
Purpose: let a fresh coordinator and director, in a new Claude project, continue the build without any context from the old thread.

## Read in this order

1. This file.
2. `docs/handoffs/2026-12-04-owner-build-directive-full.md`: the owner's full directive. This is the instruction set. Sections 16 (stop conditions) and 19 (mandatory stop before Fable) are binding.
3. `docs/handoffs/2026-12-04-phase2-architecture-map.md`: the architecture map, prototype evidence, and acceptance criteria.
4. `docs/handoffs/2026-12-04-winui3-build-directive.md`: the shorter in-repo summary (commit 0a2a1a7). If it differs from the full directive, follow the full directive.
5. `HANDOFF-2026-12-04.md` (working-tree copy, see below): the reliability review of the prototype.

## Where things are

| Item | State |
|---|---|
| Repo | `C:\Templar Archives\Forge\High Templar`, remote `firestarterpro/high-templar` (public) |
| Build branch | `feature/winui3-2-0`, based on `origin/main` 0a2a1a7, pushed |
| Pull request | Draft [PR 5](https://github.com/firestarterpro/high-templar/pull/5), "High Templar 2.0: functional WinUI 3 rebuild". Stays a draft until functional acceptance. |
| Local `main` | Still at f864245, one commit behind `origin/main`. It was deliberately not moved. Fast-forward it whenever convenient; nothing local is on it. |
| Owner's uncommitted work | In the main checkout, carried onto `feature/winui3-2-0` and still uncommitted: `HANDOFF-2026-12-04.md` (reliability-review additions, to keep), and `PasteProbe.cs` plus `Program.cs` (the `--focus-watch` probe). |
| `Recycle Bin/` | Untracked folder at the repo root holding a built `HighTemplar.exe`, `Offline/`, `PsionicSpeechPortable/`, `START-HERE.txt`. Never commit it. Phase 3 should add `Recycle Bin/` to `.gitignore`. |
| Worker worktrees | None exist. A Phase 3 worker was started in an isolated worktree and stopped by the owner a few minutes later. It left no commits, no branch and no worktree, so there is **no partial Phase 3 code**. An earlier status message said partial work was kept in a worktree; that was wrong. |
| Installed app | Unchanged. The prototype is still the Start Menu app. Nothing was installed or uninstalled. |
| Logitech processes | Never touched. |

## Phase status

- 🟢 **Phase 1: Reconcile.** Done. Local and remote compared, the owner's changes kept, and the feature branch created. Repo intelligence: project id `proj-high-templar`; `scan` and `analyze` run; the task searches found the directive, the reliability handoff and the prototype sources. (Note: `status` does not take `--project` in the current CLI; `scan`, `analyze` and `search` do.)
- 🟢 **Phase 2: Architecture and criteria.** Done. See `2026-12-04-phase2-architecture-map.md`.
- 🟢 **Phase 3: Engine, state machine, persistence and tests.** Done (updated 2026-12-05). See `2026-12-05-phase3-engine-handoff.md`. Mode system added after it (commit 51ca759, 224 tests): `2026-12-05-mode-redesign-spec.md`, owner decisions at its end. The Phase 3 worker brief below is historical.
- 🟡 **Phase 4: Windows services.** Owner said go on 2026-12-05. `net8.0-windows` projects compile in the cloud container with `EnableWindowsTargeting=true` (compile-only; nothing Windows-specific can run there, so live checks stay with the owner in Phase 7). First slice built and compiled (see `2026-12-05-phase4-windows-handoff.md`); UIA and protected-field detection are still open and block shipping. Audio capture, global hotkeys, destination tracking, insertion strategies and app profiles, clipboard policies, and a non-activating HUD window style.
- 🔴 **Phase 5: WinUI 3 surfaces.** Command Center, Storm HUD, Invocation Palette, single-instance behavior, MVVM Toolkit and DI composition.
- 🔴 **Phase 6: Logi Cool J IPC.** A transport spike first (named pipes vs local activation/protocol), then the versioned contract, the High Templar endpoint, and the Logi Cool J adapter and mappings. A read-only fact-gathering worker was started and stopped with no results, so this also starts from zero.
- 🔴 **Phase 7: Acceptance.** Run the automated suite once, then the live matrix from directive section 14. **Each live step needs one bounded test notice and the owner's yes** (microphone, simulated keys, clipboard, external apps, elevated targets, Logi hardware).
- 🔴 **Phase 8: Install and stop.** Replace the Start Menu entry ("High Templar: Psionic Storm"; shortcut "High Templar - Psionic Storm"), preserve state, and write the final 20-point report plus the Fable handoff. Then STOP. Do not invoke Fable.

## Decisions made so far

1. **Feature branch.** All 2.0 work goes on `feature/winui3-2-0`, with the prototype on `main` as the rollback point.
2. **`--focus-watch` probe.** Excluded from production and kept uncommitted as a reference. The owner took this default. The review found it can't reproduce the real symptom because nobody speaks during it.
3. **`HANDOFF-2026-12-04.md` additions.** Preserve. Don't commit them until the owner accepts that text; don't discard them either.
4. **Layout.** The new solution `HighTemplar.sln` sits at the repo root, with projects under `src/` and tests under `tests/`. The prototype `HighTemplar.csproj` and its files stay buildable until acceptance.
5. **State location.** The new protected store is `%LOCALAPPDATA%\HighTemplar2\` (DPAPI, CurrentUser). Migration from the prototype's state is read-only and never modifies or deletes the old file.
6. **Toolchain.** .NET SDK 8.0.428 is installed, and api.nuget.org is reachable. The WinUI 3 templates are **not** installed and Visual Studio was not found, so reference the Windows App SDK NuGet packages directly in a hand-written csproj (unpackaged, `WindowsPackageType=None`). If `dotnet build` can't compile WinUI XAML without Visual Studio, that is a directive stop condition ("required tooling unavailable"): ask the owner once, with options.
7. **Providers.** Carry over Groq (Whisper Large v3 Turbo for transcription, GPT OSS 20B for transforms, both on Groq's free plan) and the prototype's offline Whisper path. No paid or metered services.

## Working rules for the new project (owner's standing preferences)

- **Director:** Opus 5.5 at Medium effort with Ultracode on. Workers: Haiku for gathering and search, Sonnet for implementation. **Never open or invoke Fable.**
- **One worktree per worker.** Never let a worker share the main checkout; it holds the owner's uncommitted files. Have each worker commit to its own branch early and often, so a stopped worker still leaves something to merge. (This thread lost its Phase 3 worker's output because nothing had been committed yet.)
- **A handoff doc at each phase checkpoint** in `docs/handoffs/`, so the next phase can start in a fresh director thread.
- **Progress updates** show the full phase list with 🟢 completed, 🟡 current, 🔴 pending and ⚠️ blocked. Report only phase transitions, not file-by-file narration.
- **GitHub is sync only.** Workflows stay manual (never enable automatic Actions). Push once per meaningful stopping point. PRs and merges are pre-approved for this project within the directive's limits, so self-merge after local checks. Never merge anything touching secrets, destructive data operations or unresolved owner decisions.
- **Test once at the end** of a build. No interim test gates.
- **Builds** run `dotnet build-server shutdown` afterwards.
- **Installers** must run from a normal PowerShell window, because the Claude app redirects `%LOCALAPPDATA%`. Give the owner the command instead of running installs from inside Claude.
- **PowerShell for the owner** is Windows PowerShell 5.1, with all steps in one command wrapped in `& { }` and the output copied to the clipboard.
- **Never stop the Logitech processes yourself** (logioptionsplus, the Logi agent, LogiPluginService). Logi Cool J has an owner-confirmed stop mode for that.
- **Logi Cool J public/private split.** The private half is `firestarterpro/logi-cool-j-private`. Never put private profile or hardware evidence in the public repo.
- **Never commit** secrets, transcripts, audio, private runtime state, `bin/`, `obj/` or `Recycle Bin/`. Deletes go to the Recycle Bin, never permanently.

## Logi Cool J context for Phase 6 (from the coordinator; verify before relying on it)

- The Logi Cool J v3 app is installed at `%LOCALAPPDATA%\LogiCoolJ\app`, with a tray icon, a Settings page and close-to-tray. The repo is `C:\Templar Archives\Forge\Logi.Cool.J`, on branch `v1/integration`, with two untracked files (`REDO_SUGGESTIONS.md`, `REDO_SUMMARY.md`) that aren't ours.
- Stop mode is owner-verified: it passed at about 2:45 AM Central (commit c903821). Hand Back restores the Logitech processes.
- Logi Cool J's own Back routing (commit 5546bf0) is **not yet proven** after the Lift sleeps or reconnects.
- The Lift Back gestures route through Logi Cool J.
- Experience Lab (branch `experiment/experience-lab-waves`, 30 experiences, not yet reinstalled) has a working pattern for the live Keypad and Dialpad adapter, including auto-reconnect. Reuse it for the High Templar adapter.

## Phase 3 worker brief (ready to reuse)

Give this to a Sonnet worker in its own worktree branched from `feature/winui3-2-0`:

> Implement Phase 3 of High Templar 2.0. Read `docs/handoffs/2026-12-04-phase2-architecture-map.md`, sections 5, 6, 7 and 12 of `docs/handoffs/2026-12-04-owner-build-directive-full.md`, and the Parked and review sections of `HANDOFF-2026-12-04.md`. The prototype (`State.cs`, `Groq.cs`, `OfflineWhisper.cs`, `Microphone.cs`, about 2,450 lines of C# in total) is the behavior reference; don't copy `MainWindow.cs`.
> Create `HighTemplar.sln` with `src/HighTemplar.Engine` (state machine Idle→Arming→Listening→Segmenting→Transcribing→Transforming→Inserting→Completed/Failed; one coordinator for tap, hold and hands-free; typed `Transcript` with raw and transformed text kept separately; a `ReasonCode` enum including the eight distinct target reasons; `InsertPreference`; `ClipboardPolicy`; pure segmentation functions with startup-sound exclusion, overlap, a hard limit cut at silence, and idle stop on an injectable clock; provider interfaces with bounded, classified retry; raw text persisted through `ITranscriptStore` before any transform or insert; empty or punctuation-only takes never inserted; a last-three recent-transcripts service; a typed `IDiagnostics` event that has no free-text field), `src/HighTemplar.Application` (use cases plus DI registration, with no Win32), and `src/HighTemplar.Persistence` (a DPAPI store at `%LOCALAPPDATA%\HighTemplar2\`, a read-only tested migration from the prototype's state format, and a JSON-lines diagnostics writer). Port the Groq providers behind the interfaces, and port offline Whisper or stub it with a clear reason code. Write xUnit tests in `tests/HighTemplar.Tests` covering every automated item in directive section 14 that does not need Windows services. Add `Recycle Bin/` to `.gitignore`.
> Rules: deterministic tests (no mic, network, keys, clipboard or real key); never read real user state or credentials; don't modify `PasteProbe.cs`, `Program.cs` or `HANDOFF-2026-12-04.md`; commit early and often on your branch; build and test once at the end, then run `dotnet build-server shutdown`. Report the branch, commit, test counts, what was ported or stubbed, and the interfaces Phase 4 must implement.

Parallel option: a Haiku worker can do the Phase 6 read-only fact gathering at the same time. The questions are: what Logi Cool J v3 is technically (Actions SDK plugin vs standalone app), what IPC it already uses, how keys and dials map and show feedback, how the Experience Lab adapter reconnects, where the public/private split falls, and its uncommitted files.

## Next step

**Current (2026-12-05):** Phase 4 is in progress in the Phase 3 thread. Read the Phase 3 handoff and the mode spec first. Owner-pending items: Gemini provider decision, rebuild the prototype once on Windows, confirm `Continuous` maps to hands-free, Copilot builds the glossary generator. Phase 5 must include the cap meter UI. The Logi Cool J integration design moved to its own thread (owner request, 2026-12-05).

Original next step (Phase 3, done): in the new project: the director (Opus 5.5, Medium, Ultracode) reads this file, confirms `feature/winui3-2-0` and PR 5 are as described, and starts Phase 3 with the brief above. Phase 6 fact gathering can run alongside it.

## 🅿️ Parked

- The prototype issues to fix (not carry) are listed in the Phase 2 map: the fixed 700 ms clipboard restore, Win+V history exposure, a failed rewrite dropping the raw text, punctuation-only pastes, and mid-word hard cuts.
- Update the High Templar project record (`stacks-attacks/index/sources/proj-high-templar.md`) only when the verified state changes. It hasn't changed yet.


## Director directive 2026-12-05: Logi Cool J functional companion

Contract and spec are on this branch (merged from PR 6): `docs/contracts/logi-surface-v1.md`, `2026-12-05-logi-console-integration-spec.md`, `2026-12-05-logi-design-decisions-handoff.md`. Read them before the companion phase. Do not let this derail the WinUI functional build.

- **Ownership.** High Templar owns dictation and session state, modes and one-shot modes, transcript content, last three takes, semantic chunking (Storm Lens data), selection, transformations and derived previews, insertion, clipboard policy, usage, privacy state and diagnostics. Logi Cool J owns MX console input, physical page manifests, key rendering, dial and roller interpretation, device connection and hardware feedback. The protocol is views plus intents, never physical pages.
- **Five initial surfaces:** Modes, Takes, Storm Lens, Selected Text, Session/Status.
- **Storm Lens.** Grid Lens is required: surface-sized cells, stable opaque ids tied to an exact text version; select, move, page, copy, insert, derived transform, open in Command Center. Range Lens is capability-gated: ship it only if cheap, else advertise it unavailable and ship single selection. Focus Lens is reserved for the Fable phase.
- **Transcript safety.** High Templar is authoritative. Logi must never parse transcript semantics, create chunk boundaries, rewrite or persist transcript text, or decide insertion safety. Raw stays durable; transforms make derived versions; no keypad action replaces source text in v1.
- **IPC.** Run the bounded transport spike first; named pipes are a candidate, not a given. Contract needs handshake and version negotiation, capabilities, reconnect and resubscribe, request/response intents, state events, sensitive-body handling, privacy blank, synthetic fixtures. No shared mutable files or simulated shortcuts as the primary path.
- **Hardware.** Do not require a big-dial press (must work mapped to a Dialpad button). Encode no Options+/dynamic-folder lifecycle assumptions.
- **Test policy.** Before asking for physical testing, check existing evidence, read-only inspection, unit/simulation/integration tests, deterministic readback and automatic rollback. Ask only for irreducibly physical behavior.
- **Order.** Engine/Application/Persistence, Windows reliability, Command Center, passive Storm HUD, Invocation Palette, transcript recovery, mode system, insertion/target compatibility, diagnostics, then the companion endpoint. Fable stays last: after acceptance, stop and write the bounded design handoff. Fable does not redefine engine, Windows or IPC architecture.
- **GitHub.** Keep the contract on the functional branch; do not merge unfinished work to main for visibility. At the checkpoint, test once, update GitHub and report: phase, implemented companion capabilities, advertised-unavailable capabilities, tests and evidence, remaining owner-only observations, exact stopping point before Fable.
- **Gap noted:** the engine has no chunk or selection model yet. It belongs to the companion phase (`StormLens` in Engine, fed by `Transcript`).


## Build sequence update 2026-12-05 (owner)

Order of work: (1) finish WinUI (Phases 4 and 5); (2) generic context, research and PowerMode architecture; (3) Storage Index integration; (4) Logi companion contracts and endpoint; (5) **stop at the Gemini adapter**, which stays behind an interface; (6) produce the finished contract so a Gemini research pass can be run against it. Then wire only the Gemini pieces the owner approves. Gemini's model catalog must not dictate High Templar's architecture, and Gemini is told not to redesign the application.

Safe to define now (no Gemini-specific behavior):
- Storage Index as project and context retrieval; High Templar recognizing the current project or topic.
- Research presets: GitHub, YouTube, Reddit, official/web, and combinations.
- Prompt Builder: speech plus project context plus requested research sources become a strong research or coding prompt.
- Selected-chunk voice editing contract (builds on the Storm Lens selection; edits are derived versions, raw stays durable).
- Spawning Pool/Arbiter supplies credentials when needed (never stored in the repo).
- Dark Swarm: optional provider and orchestration plumbing, not a filter over the owner's information.
- Observatory: provider usage and cost tracking (extends the existing `UsageMeter` and caps).

Open until a single focused Gemini verification pass answers: (1) exact models for Prompt Builder, grounding and voice editing; (2) exact API contracts (live audio, structured output, grounding, whether `source_text` editing works as claimed); (3) what Gemini retrieves itself (Search, GitHub, YouTube, Reddit) versus what High Templar must retrieve; (4) current prices and quotas; (5) billing controls (prepaid, project spend caps, behavior at the cap, auto-reload staying off); (6) paid-tier data handling; (7) stable versus preview features. Owner-supplied pointers: ai.google.dev pricing, billing and transcribe docs (unverified by me). The no-paid-or-metered-services rule stays in force until the owner approves.

Engine consequence: model the generic layers as interfaces (`IContextSource`, `IResearchSource`, `IPromptBuilder`, `ISelectedChunkEditor`, `IUsageReporter`) with Gemini as one optional implementation. Define them in step 2, not before WinUI is done.

Gemini research (2026-12-05): saved as `2026-12-05-gemini-research-pass.md`, labeled Gemini-sourced and unverified. It feeds the Gemini adapter stage only; no wiring before that stage and the owner's approval. Apply its rules to the interfaces now: 402 non-retryable and 429 fallback-worthy, `store:false`, inline audio only, `source_text` edits only on already-captured text.


## Handy-informed directive 2026-12-05 (owner)

Direction: borrow proven subsystem ideas from Handy (local speech mechanics), do not merge or embed the Handy app (Tauri/Rust/React) and do not copy its UI. High Templar keeps its stronger Windows control (UIA, target inspection, protected fields, insertion fallbacks), WinUI app, Logi Cool J endpoint and project-aware modes.

**License: Handy is MIT (verified by the owner). Owner decision 2026-12-05 (reverses the earlier reference-only note): this is a personal project, so Handy code may be used as needed. Record every borrowed file in a `THIRD-PARTY-NOTICES` file with Handy's MIT notice and keep Handy's name, logo and brand assets out. Before any final or public release, revisit: confirm attribution is complete and no Handy branding remains.** Earlier lookup detail: the code is MIT licensed; Handy's name, logo, icon and brand assets are not open source. Rules: any borrowed code keeps the MIT notice and attribution (record it in a `THIRD-PARTY-NOTICES` file), and no Handy branding is used. Ideas and public documentation need no notice.

**Contracts added now** (`src/HighTemplar.Engine/Pipeline/ExtensionContracts.cs`, 231 tests pass), reusing what exists:
1 and 3. `ITranscriptionProvider` and `TranscriptionRequest` already exist; `TranscriptionResult` added (text, stage, language, warnings) with `FromText`. Existing providers are unchanged.
2. `IVoiceActivityDetector` plus `PassThroughVad` default (Silero is later).
5. `TranscriptStage`: LivePreview, Raw, Final, Transformed.
6. `InsertionTransaction` (target, intended text, strategy, outcome, recovery text, previous clipboard text held in memory only, `NeedsRecovery`). `WinInsertionService` is not yet changed to emit it.
7. `ITranscriptHistoryStore` (retention count, audio retention off by default, clear). `ProtectedTranscriptStore` does not implement it yet.
8. `ICustomVocabularyProvider` with `GlossaryVocabularyProvider` over the existing glossary; `ToHints` caps and dedupes.
9. `ProviderCapabilities` and optional `IProviderCapabilitySource`.
10. `ChunkRef` (transcript id, text version, chunk id): opaque, for the Logi surface.

**Companion phase (experiments, not unconditional dependencies):** Parakeet V3 provider spike, Silero VAD, local recoverable history, Storage Index vocabulary, provider-selection controls, selected-chunk voice editing, Logi mappings, and one bounded hardware comparison against offline Whisper (warm-start and final latency, project-name accuracy, CPU and memory, short versus long, vocabulary behavior).

**Kept outside this phase:** Gemini model ids, prices and limits; Reddit, YouTube and GitHub retrieval; broad Dark Swarm changes; Fable visual work; Handy's UI.

Phase 5 status (2026-12-05): first slice pushed, see `2026-12-05-phase5-winui-handoff.md`. View models and the Windows composition are tested; the WinUI project is written but uncompiled (needs a Windows build). Next in the sequence: finish Phase 5 gaps (palette window, settings page with cap editing, hold-to-talk, tray), then the generic context, research and PowerMode interfaces, Storage Index integration and the Logi endpoint.

Phase 5 completion (2026-12-05): palette, settings with editable caps, hold-to-talk, tray, recovery, UIA insertion path built and tested where possible; see `2026-12-05-phase5b-winui-handoff.md`. WinUI XAML still uncompiled.


## Companion engine layer 2026-12-05 (context, research, Storm Lens, pipe spike)
Done engine-side and pushed; see `2026-12-05-context-research-layer-handoff.md` for the map, owner-only checks and wiring still to do. Stops before the Gemini adapter. Fable not started.

## Route from the stopping point (owner, 2026-12-05)
Consolidated evidence report (`2026-12-05-consolidated-evidence-report.md`), then the owner's physical checks, then Gemini as an independent verifier of the finished contract and build (not another redesign), then reconcile its findings, then functional freeze, then the owner's authorization for Fable, then Fable beautifies the working product, then final acceptance, then merge PR 5 to `main`.


## Route update and Dark Swarm boundary (owner, 2026-12-05, after AGY pass 2)
**Finish line, replacing the route above:** picks (owner decisions below) -> AGY delta verification -> functional freeze -> AGY builds the main WinUI/Psionic UI -> High Templar x Logi Cool J real-use acceptance -> Fable as an optional light polish only -> merge to `main`.

**Owner decisions of 2026-12-05 (implemented in the repair branch, see `2026-12-05-repair-engineer-delta-report.md`):**
1. No in-speech transcript text for the freeze. While speaking the surface publishes accurate recording and listening state; transcript chunks appear after a completed pause or segment; true partial transcription is advertised unavailable. Revisit local Parakeet and Silero partials after the freeze.
2. Per-minute and per-hour provider limits for the calls High Templar itself makes (Groq speech and Groq text), enforced before the call. High Templar is responsible only for immediate dictation-provider limits.
3. Letters, digits, Space and other printable keys are rejected as hold-to-talk keys. F9 and the other non-printing keys remain valid.
4. Dictated text stays excluded from Windows clipboard history and the cloud clipboard. High Templar transcript recovery is authoritative.
5. Explicit local Copy of a protected take stays. Protection is sticky. A protected take is never automatically inserted elsewhere, never sent for external rewriting, never shown as text on Logi Cool J surfaces, and never routed to Dark Swarm or any external provider. Logi receives masked metadata only.

**Dark Swarm boundary.**
- **High Templar owns:** microphone and audio lifecycle, VAD and segmentation, the immediate speech-to-text choice, dictation modes, transcripts and recovery, target and insertion safety, clipboard policy, local per-provider dictation caps, and Storm Lens transcript state. It exposes provider usage and capacity as read-only data so Dark Swarm can read it later.
- **Dark Swarm owns:** cross-project intelligence, research and provider routing, shared model selection, sanitized hosted NIM evaluation routing, explicitly authorized paid Gemini routing, and broader context retrieval and synthesis.
- **Storage Index and the project registry** stay context sources. High Templar keeps no copies of them.
- **Dark Swarm is never on the Start, Speak, Transcribe, Transform, Insert path.** Later, High Templar may ask it for context through a bounded interface instead of growing its own context subsystem.
- **Protected takes, secrets and credentials are never sent through hosted NIM** (or any hosted provider).


## Sibling repo check (2026-12-05, before the native UI build)
Science Facility and Evolution Chamber reviewed read-only; neither affects the UI build or the Dark Swarm boundary. Route unchanged: Opus 5.5 Medium builds the native Psionic UI from a1b25cc -> Sonnet 5.5 cleanup -> fresh AGY UI review -> Fable optional -> physical acceptance -> merge, no auto-merge. Feature head 713948c, Logi PR 14 still draft. See `2026-12-05-sibling-repo-check-before-ui-build.md`.
