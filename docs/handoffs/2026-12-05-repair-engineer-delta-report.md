# High Templar 2.0: repair engineer delta report

Date: 2026-12-05. Role: repair engineer (not final verifier, not visual designer). No UI or visual work was done.

## 0. Where things stand

| Repo | Branch | Commit | PR |
|---|---|---|---|
| firestarterpro/high-templar | `repair/functional-2026-12-05` (based on `feature/winui3-2-0` at `63732ba`) | `3c312e2` AGY first-pass fixes, `49372bb` repair pass, `80d549f` integration, merged pass-2 and review fixes up to the commit that contains this file | draft PR 5 is `feature/winui3-2-0`; the repair branch is a separate draft PR into it |
| firestarterpro/logi-cool-j | `feature/high-templar-surface` | `83230b3`, `24536e0`, `103e97d`, `cbdc8f7` (on top of `bb6d8bc`) | draft PR 14 |

Checkpoint (all run on this PC, [auto]): `HighTemplar.sln` builds with 0 errors and 0 warnings; main tests 533/533; Windows tests 185/185; speech tests 5/5 (run twice, same result); `dotnet build src/HighTemplar.WinUI -c Release -r win-x64` clean with 0 warnings. Logi surface tests 47/47. Logi core has one failure, `PlanningTests.RealLayoutPlansEveryKey`, which also fails on Logi `master` (unrelated, already known).

**AGY pass 2 was reconciled.** It arrived as the owner's 09:48 UTC message in the thread; my first version of this report wrongly said it was not found. Section 2b covers each pass-2 item, section 2c the adversarial review of the repair. Defect ids: AGY F1 to F3 and S1 to S4 and M1 to M4 as AGY named them, plus R1 to R11 for defects I reproduced myself.

Labels: **confirmed** means reproduced by a failing test or by code evidence before the fix; **disproven** means evidence shows the claim is wrong. No finding was disproven in full. F3 is confirmed as a limitation, not a defect.

## 1. AGY pass-1 findings

| ID | Verdict | Root cause | Fix | Tests | Remaining limitation |
|---|---|---|---|---|---|
| F1 `record.hold` capability | Confirmed (minor) | Host advertises `record.hold=false` (hold-to-talk is not driven over the pipe) while the contract doc said `true`. | Contract updated to `false` with the reason. | Capability assertion in `SurfaceTests`, and `record.hold.start` answers `unsupported`. | Hold over the pipe is not implemented. |
| F2 three compiler warnings | Confirmed | Unused parameter, unused field, a possible null dereference. | Removed or guarded. Build is 0 warnings. | Build gate. | None. |
| F3 clipboard not restored after paste | Confirmed as designed, not a defect | A paste ends `Unconfirmed`, and restore happens only after a confirmed insertion, so the pasted text stays on the clipboard. The `PreservePreviousText` policy exists but no UI exposes it. | No code change. Documented. | A test pins the policy decision and reason. | Previous clipboard text is not restored after a paste by default. |

## 2. Defects found in the repair pass

### R1 Coordinator wedge (lifecycle) - confirmed
- Root cause: any throwing `TakeCompleted`, `SessionEnded` or state-changed subscriber, a throwing diagnostics writer, an unexpected exception inside `ProcessSegmentAsync`, or an exception during start left the session permanently `AlreadyRunning` with the microphone still open.
- Fix: each subscriber is invoked in isolation; diagnostics writes never throw; `StartAsync` and the process loop convert unexpected exceptions to `Abort`/`Failed` with the new `ReasonCode.InternalError`; capture is disposed in a `finally`; faults from the pump or process task are observed.
- Tests: `CoordinatorLifecycleTests` (throwing take, state and session-ended subscribers, an unexpected exception in one take, throwing diagnostics; the session ends cleanly and a new one can start).
- Limitation: releasing hold-to-talk during Arming still drops the audio.

### R2 Surface endpoint races - confirmed
- Root cause: `SurfaceEndpoint` state (lens, subscription set, dictionaries, pending queue) was mutated by the pipe thread and by app-thread `Refresh` calls at once. Two drains could also reorder messages, and a response could be overtaken by events caused by it.
- Fix: one gate in the endpoint, `Pending` is a `ConcurrentQueue`, `greeted` is volatile; the pipe connection holds an ordering semaphore across handle, send-response and drain, and the drain takes the same lock.
- Tests: `EndpointConcurrencyTests` (app-thread refreshes against pipe-thread requests do not corrupt the endpoint).
- Limitation: the connection-level response-before-event ordering is by construction (one lock) and has no dedicated test; no soak test beyond the unit stress run.

### R3 Protected-field TOCTOU - confirmed
- Root cause: a field that became protected between the caller's check and the insertion service's re-observe produced `Held` and a clipboard write instead of a refusal.
- Fix: a protected field found at re-observe returns `Refused` and nothing is written to the clipboard.
- Tests: `InsertionServiceRepairTests`.

### R4 Fail-open protection evidence - confirmed
- Root cause: when UI Automation could not answer for a browser or Electron field, the field was treated as safe, and a hung UIA call could block the Inserting state.
- Fix: new `ControlHeuristics.ResolveProtection` and `TargetInfo.ProtectionUnverified`; `TargetEvaluator` returns the new `ReasonCode.TargetProtectionUnverified`, and the planner returns copy-only. UIA reads are bounded to 1.5 s. UIA is only used for the foreground window that is not our own process. The process handle is disposed.
- Tests: `ProtectionEvidenceTests`.
- Limitation (decision): fail-closed means the first take into a browser whose UIA tree has not warmed up may become copy-only instead of pasting. I chose that over a possible paste into a password field. UIA3 threading and apartment behaviour is unverified live.

### R5 No insertion serialization - confirmed
- Root cause: clipboard write plus keystrokes had no process-wide gate across the coordinator, the surface path and recovery.
- Fix: a gate in `WinInsertionService` around insert and copy.
- Tests: `InsertionServiceRepairTests` (concurrent calls do not interleave).

### R6 Degradable targets returned `Held` - confirmed
- Root cause: for elevated or unsupported targets the coordinator comment assumed the service falls back to copy-only, but the service returned `Held`.
- Fix: `TargetEvaluator.IsDegradable` is the single rule (elevated, unsupported, protection-unverified); the service degrades to a copied-only outcome with the reason.
- Tests: `InsertionServiceRepairTests`.

### R7 Production DI never registered the clipboard reader - confirmed
- Root cause: `IClipboardReader` was not registered, so clipboard-reading modes silently saw no clipboard. The composition root lived in the WinUI project and was untested.
- Fix: `ClipboardTextReader` registered; the shell registrations moved into `AddHighTemplarShell` in the ViewModels project and `App.xaml.cs` calls it.
- Tests: `ProductionCompositionTests` builds the full production container and resolves every shell service and the surface adapter.

### R8 Cross-repo contract drift - confirmed (the largest defect)
- Root cause: the Logi parser expected invented shapes (`items`, string mode ids, `pack`, `capPercent`), while the host publishes the section 6.1 shapes. The Logi handshake applied the subscribe snapshot only for lens and selection, so session, modes, takes and usage stayed empty. The Logi simulator pushed snapshots as events, but the real host answers subscribe with the snapshot and pushes nothing. Logi sent mode ids as strings and the host's `GetValue<int>` threw. The host lacked `transcript.select` and `transcript.transform`, and returned `ok:true` for host `ok:false` answers (the response overwrote `ok`).
- Fix (High Templar): `FromHost` maps `ok:false` plus `reason` to an error response with that code; mode ids may be numbers, numeric text or names; new intents `transcript.select` and `transcript.transform`; `selection.highlight` answers `unavailable`; `transcript.copy` and `transcript.insert` return `protected_target` or `unavailable` when nothing landed.
- Fix (Logi, `83230b3`): `ViewParser` rewritten for the 6.1 shapes, the handshake applies every subscribe body, numeric ids are sent back as numbers, the simulator emits real host shapes and answers subscribe with a snapshot.
- Tests: `SurfaceIntentConformanceTests`, `SurfaceContractFixtureTests` (the real host generates golden JSON in `docs/contracts/fixtures`; run with `HT_UPDATE_FIXTURES=1` to regenerate), and on the Logi side `HighTemplarFixtureTests` (parser over copies of the fixtures plus a subscribe-snapshot client test).
- Limitation: the fixtures are copied by hand between repos. A drift between the copies is not detected automatically. `transcript.transform` is covered on its failure path only.

### R9 Storm Lens semantics - confirmed
- `Live` was true during Transcribing and flagged the previous take; it is now true only for the newest shown take while Transforming.
- A chunk selection carried across different transcripts; it now carries only across versions of the same transcript id.
- `Relayout` with empty text left active chunk 0 and zero chunks; guarded.
- Tile text could contain newlines and cut surrogate pairs; text is flattened and truncation never splits a pair.
- Protected takes: previews and cells show a bullet mask, and `Protected` is wired into the view.
- Tests: `StormLensRepairTests`, `SurfaceHostAdapterTests`.

### R10 Host adapter reload race - confirmed
- Root cause: an older, slower read could overwrite a newer list.
- Fix: reload sequencing (requested vs applied).
- Tests: `SurfaceHostAdapterTests`.

### R11 Surface insert not recorded - confirmed
- `InsertAsync` through the surface now records `LastInsertion` on the transcript and reloads.
- Limitation: the surface path does not write to the `InsertionTransactionLog`.

## 2b. AGY pass 2 (owner's 09:48 UTC message), finding by finding

AGY's second pass reached me late: the owner had pasted it in the thread and I missed it, so my first version of this report said it was not found. Each item below was first verified read-only by an independent reader and then challenged by a second one (22 reader runs over 11 clusters); the fixes were written in isolated worktrees and merged; the merged result was then reviewed adversarially a third time (section 2c). Nothing here is taken from AGY's wording alone: every verdict comes from the current code.

| AGY id | Verdict | Root cause | Fix | Tests (new files) | Remaining limitation |
|---|---|---|---|---|---|
| S1 schema drift on 4 of 6 views and 3 intents | **Confirmed**. Already fixed in the first pass (R8); re-verified field by field | Parser and host disagreed on shapes, ids and snapshots | First-pass fixes, plus: host `Str()`/`Int()` never throw on a wrong JSON type (bad input is `bad_request`, never `internal`); a numeric or numeric text mode resolves to the mode; Logi shows a short toast for host refusals (`PROTECTED`, `NOT AVAILABLE`, `NO TAKE`, `FAILED`, never host text); Logi sends the host mode name for `selection.transform`; Logi reads a wrong-typed `ok` or `code` as not ok; fixture directories are compared by a parity test | `Pass2EngineSurfaceTests`, `SurfaceS1ContractTests`, `EnvelopeTolerantReadTests`, `HighTemplarFixtureTests` | `app.open` and `selection.open` only foreground Command Center (documented). `SurfacePipe` handles one request at a time per connection, so a long `selection.insert` or `selection.transform` can still delay a ping past Logi's 4 s timeout. The fixture parity test returns without comparing when the High Templar checkout is not beside the Logi checkout |
| S2a no streaming or partial transcription | **Confirmed as a product limit, not a defect** | Audio goes to the speech provider only after a pause or stop cut | None. Contract section 5.2 now states exactly that v1 has no in-speech text and what `live=true` covers | Documentation only | **Owner decision needed**: v1 shows recording state during speech and the take after the cut. In-speech text needs a streaming or chunked provider (Parakeet/Silero are measured but not wired) |
| S2b stale text flagged live | **Confirmed** (the first pass narrowed it; a window remained) | Live was derived from state plus "newest take", not from the take actually being processed | The coordinator publishes the id of the take being processed; `Live` is true only for that take and only while Transforming; a Live or protected change on unchanged text now republishes the lens | `Pass2EngineSurfaceTests`, `Pass2bEngineRepairTests` | During Transcribing there is no new text, and the keypad still shows the previous take unflagged (the session state is the signal) |
| S3a pipe and endpoint races | **Confirmed**, fixed in the first pass (R2) | See R2 | See R2 | `EndpointConcurrencyTests` | Response ordering is by construction (one lock) with no dedicated test |
| S3b WinUI collections mutated off the UI thread | **Confirmed** (also reproduced by reading: take completion runs on a pool thread, `Mirror` enumerates on the UI thread) | `CommandCenterViewModel` mutated `ObservableCollection`s and HUD state from the pool; nothing marshalled | The view model now takes a marshaller at `Attach` and posts every engine event to the UI thread; refresh uses a generation counter and applies results in one block; `Mirror` snapshots ids together with the rows; in production an enqueue failure runs the work inline so awaiters never hang; the unhandled-exception hook logs and keeps the app alive only after startup | `Pass2AppViewModelThreadingTests`, `Pass2bAppShellTests` | No UI test for `MainWindow`; without a marshaller (unit tests only) the view model runs inline |
| S4a protected text leaks to the keypad | **Confirmed** (the first pass masked only after the insertion result existed) | Protection was inferred late from `LastInsertion` | `ProtectedDestination` is stored on the transcript from the first save (backward compatible JSON); previews, lens, selection, recovery log and recovery window mask or omit it; a protected take is never sent to the rewrite provider and never typed into another window; copy by explicit user action stays allowed; protected-destination check wins over window-closed; destination is re-observed per take (hands-free sessions) | `Pass2EngineProtectionTests`, `Pass2bEngineRepairTests`, `Pass2AppNoticeAndRecoveryTests`, `Pass2CrossAreaTests` | Masked pages still reveal roughly how long the text is (chunk and page counts). The first audio is still sent to the speech provider, which cannot be avoided. A failed per-take observation marks the take protected (fail closed), which can cost a typed insert after a transient UIA failure |
| S4b UIA created on the WinUI thread, fail-open on COMException | **Partially confirmed**. The fail-open half was fixed in the first pass (R4); the threading half was real | `UIA3Automation` lived on the UI thread and calls came from the pool | A dedicated long-lived worker thread with a single-slot request, one deadline for slot wait plus run, a wedged flag, and one atomic state (idle, writing, abandoned) so a timed-out write can never also be pasted; `IsPassword` read failure and non-edit focus feed the fail-closed logic | `Pass2WinUiaTests`, `Pass2bUiaInsertTests` (includes a 2000-iteration race test) | Whether the UIA3 RCW is apartment-affine is unverified live; a live browser check is still needed. The first take into a browser that has not enabled accessibility may be copy-only |
| M1 modes and learning dead in production | **Partly confirmed**. `IClipboardReader` was real and fixed (R7). `PreferenceBook` was never registered or loaded: confirmed and fixed | Missing registrations | `PreferenceBook` is registered and loaded from persisted settings; the glossary read is fail-soft (a damaged file no longer loses a take); required services use `GetRequiredService`; typed HTTP clients use a pooled-connection lifetime and cookies off; tests assert the optional services are non-null in the production container | `Pass2AppCompositionTests` | Learning write-back has no producer and the glossary has no import UI (parked, so per-app learning is registered but still learns nothing). A failed first read caches an empty book until restart. `Engine/Context/*`, Parakeet and Silero stay unwired by design |
| M2 held modifiers corrupt the paste | **Confirmed** | Ctrl+V was sent while Alt/Shift/Win from the hotkey were still down | Bounded wait for release; if a modifier stays down nothing is sent and the take is copy-only with a clear reason; a chord modifier the user is already holding is not re-injected; partial `SendInput` is rolled back for the keys this call pressed | `Pass2WinInsertionTests`, `Pass2bInsertionServiceTests` | The real `SendInput` is not unit tested; AltGr layouts count as Alt |
| M2 double `ObserveAsync` | **By design, not a defect** | The second observe is the re-check right before inserting | Comment added; observation no longer blocks a thread | (covered by non-blocking tests) | None |
| M2 Win+V history exposure | **Confirmed** | Clipboard formats that exclude history and cloud sync were never set | Dictated text is written with the three exclusion formats | `Pass2WinClipboardTests` | Other apps can still read the live clipboard; no live check that Windows honours the formats. **Decision recorded:** Win+V recovery is gone for dictated text; transcript recovery remains |
| M2 clipboard memory and blocking | **Confirmed** | Leak on failure, unchecked lock, `Thread.Sleep` retries | Allocation and fill before opening the clipboard, every failure frees, async waits; UIA write has a timeout and an unverified outcome (no paste after an unverified write); foreground and Win32 control re-check right before the keystrokes | `Pass2WinClipboardTests`, `Pass2WinInsertionTests` | A DOM focus move inside a browser window between the observation and the keystrokes is not detectable without UIA |
| M3 caps | **Partly confirmed** | The audio cap was never checked before the speech provider; offline calls were counted against the cloud cap | Audio cap checked first, falls back to offline Whisper when available, otherwise fails with a plain message; only successful provider calls count; a long `Retry-After` gives up instead of sleeping and retrying | `Pass2EngineCapsAndLifecycleTests` | **Not built, owner decision:** per-minute limits (RPM/TPM) and Groq's hourly audio limit; documented as not implemented in v1 |
| M4 hold key bleeds into other apps and ignores modifiers | **Partly confirmed** | Polled without modifiers | A hold key pressed with Ctrl/Alt/Shift/Win never starts dictation, a key already held at start is ignored, a modifier mid-hold ends it | `Pass2WinHoldTests`, `Pass2bWatcherAndAudioTests` | The key is still not swallowed. Any single letter, digit or Space is accepted as a hold key, so a printable hold key records on every press. A chord whose key lands one 15 ms tick before its modifier can still briefly start the microphone |
| M4 HUD hides the reason and never positions itself | **Confirmed (reason), partly visual (position)** | Only the label was shown | The reason text is exposed and shown, start failures reach the user, and the HUD is placed inside the primary work area on first show | `Pass2AppNoticeAndRecoveryTests` | Placement is top-centre on the primary display only and not DPI aware; the visual design belongs to the UI build |
| M4 tray icon lost on Explorer restart and ghost icon on quit | **Confirmed** | Message-only window cannot receive `TaskbarCreated`; shutdown did not wait for the delete | Hidden top-level tool window, icon re-added on `TaskbarCreated`, `WM_NULL` after the menu, deterministic teardown; the command comes from the entry that was displayed; if the tray window could not be created the app stops hiding to tray | `Pass2WinTrayTests`, `Pass2bTrayTests`, `Pass2bAppShellTests` | Not verified against a real Explorer restart |
| M4 session published before capture opens, `StopAsync` during Arming returns null | **Confirmed** | `Run` was a completed placeholder | Completion source; stop or cancel during Arming waits (bounded to about 5 s) and then cancels; abort raises `SessionEnded` with an empty result | `Pass2EngineCapsAndLifecycleTests`, `Pass2bEngineRepairTests` | A caller awaiting `StartAsync` itself still waits for the driver |
| M4 microphone falls back to the default silently, wave leak | **Confirmed** | Device not found meant device -1 with no signal | Exact, then contains, then 31-character prefix match; a visible notice when the default is used; disposal on a failed start | `Pass2WinAudioTests`, `Pass2bWatcherAndAudioTests` | Needs a real device for the open path |
| M4 quit does not stop a session or dispose services | **Confirmed** | | Ordered, bounded shutdown (stop or cancel, then dispose surface, UIA, provider) | `Pass2AppLifecycleTests` | A hung synchronous `Dispose` leaks its thread |
| M4 trace log unbounded and unlocked, history list unbounded | **Confirmed** | | Rolling locked log capped near 1 MB that creates its directory; state history capped at 256 | `Pass2AppLifecycleTests`, `Pass2EngineCapsAndLifecycleTests` | One backup generation |
| Section 3 dead code | **Confirmed as stated, mostly by design** | Context, Parakeet, Silero, project catalog are parked | None; listed as limits above | (composition test asserts what the shipped modes need) | Parked, not removed |
| Section 3 why tests missed it | **Confirmed**; addressed | No cross-repo, threading or production-DI tests | Golden fixtures from the real host consumed by Logi, a production-container test, threading tests, stress tests | See above | Thread tests that use short timers can flake on a loaded machine; the ones found were rewritten as ordering assertions |

## 2c. Adversarial review of the repair itself

A fresh set of four reviewers read the merged pass-2 diff looking for regressions and new defects. They reported 38 items. Fixed in `repair/pass2b-*` and merged: unreadable UIA values treated as empty; a late write after a timeout; the foreground check missing on the UIA path; a window where a timed-out write could also be pasted; a held modifier being released by the injected chord; tray tests that passed silently; tray teardown that could skip the quit message; a disposed token read in the hold watcher; a throwing mic-fallback subscriber failing dictation; a protected take that could still be typed elsewhere or rewritten; hands-free sessions using a stale destination; a stale toggle starting a recording on a stop request; integer wrap in step arithmetic; a retry rule that gave up too eagerly; an unbounded stop during Arming; a startup failure swallowed by the unhandled-exception hook; log rotation failure disabling logging; shutdown reading the wrong active signal; cookies retained by the new HTTP handler; and two timing-dependent tests. Deferred with the limits stated above: per-process (not per-control) trust in classic Win32 hosts, a copy-only take captured while High Templar is in front, a printable hold key, the 15 ms chord gap, and an empty preference book cached after a failed first read.

## 2d. Owner decisions, pass 3 (2026-12-05 11:29 UTC): bounded deltas only

The architecture above was not reopened. Five owner picks were implemented, each with tests. Nothing visual was started.

| # | Decision | What changed | Tests | Remaining limit |
|---|---|---|---|---|
| 1 | No in-speech transcript text for the freeze | `hello` advertises `transcript.partial: false`. While speaking, the host publishes only recording and listening state (`session.state`); the lens keeps the previous take with `live: false`; chunks appear after a completed pause or segment. Contract sections 4 and 5.2 say so and point to the post-freeze Parakeet/Silero revisit. | capability present and false; no view carries partial, interim or stream; lens stays on the previous take while Listening; contract text check | Real partial transcription is not built (owner: revisit after freeze). |
| 2 | Per-minute provider limits for High Templar's own calls | `UsageCaps` gained speech 20 req/min, 2,000 req/day, 7,200 audio s/hour and text 30 req/min, 8,000 tokens/min (adjustable, zero disables). `UsageMeter` is the limiter: sliding windows, waits up to 8 s for a full window, then speech falls back to offline when available or the take fails with `ProviderLimitReached`; a rewrite is held raw with no provider call. Admission runs per retry attempt. A read-only `UsageMeter.Capacity` model exposes used / limit / seconds-until-free. Settings Save now starts from the saved caps, so the page cannot reset the new fields. `ProviderLimitReached` maps to the surface code `cap_reached`. | 37 limiter tests (meter and pipeline) plus a Settings regression test | Minute and hour windows are in memory (reset on restart); token counts are estimates; no UI to edit the new caps; Capacity is not yet published on the pipe or in any view. Dark Swarm stays the broader routing layer. |
| 3 | Reject printable hold keys | `KeyNames.TryParse` accepts only F1 to F24, Pause, ScrollLock, Insert, Home, End, PageUp, PageDown, CapsLock. Letters, digits, Space and all other printable keys are refused, with a Settings message that says why. | rejection cases A, z, 7, Space, ; , . - / Enter Tab Backspace; F9 stays valid | A previously saved printable key is refused at load and falls back to the default. |
| 4 | Keep dictated text out of Windows clipboard history and cloud clipboard | Unchanged: already implemented (history exclusion on every insertion paste). Transcript recovery in High Templar stays authoritative. | existing tests | none new |
| 5 | Sticky protected takes, masked metadata only for Logi | A protected lens collapses to one constant masked chunk on one page (no length leak); refs are issued by `ProtectedRefIssuer` (take id plus a counter), not derived from the words; `selection.transform` and `selection.insert` answer `protected_target`; copy stays allowed and carries no text; the takes view shows a constant mask preview, `protected` flags, and no target label. Logi parses `lens.protected`, `takes[].protected`, `session.activeProtected` and receives masked metadata only. Contract section 9 states exactly what Logi gets. | new protected-surface suite (byte-identical lenses of different lengths, non-text refs, flag flip republish, transform and insert refusal in every shape); Logi parser test | Provider name still shown for a protected take; unverified-protection copy-only takes are not masked; whitespace-only protected text answers `not_found`. |

Boundary and finish line are recorded in `docs/handoffs/2026-12-04-director-handoff.md` (Dark Swarm is never on the Start, Speak, Transcribe, Transform, Insert path; protected takes, secrets and credentials never go through hosted NIM).

Fixtures changed (additive fields only): `view.lens.json`, `view.session.json`, `view.takes.json`, copied into Logi.

Checkpoint after pass 3 (this PC, [auto], run once): `HighTemplar.sln` builds with 0 warnings and 0 errors; main tests 600/600, Windows tests 197/197, speech tests 5/5; `dotnet build src/HighTemplar.WinUI -c Release -r win-x64` clean with 0 warnings. Logi surface tests 48/48.

Commits: High Templar `repair/functional-2026-12-05` at the commit that contains this file, on top of 4829507 (merges `db727a2` limits and `09a535d` surface, plus `6e38a99` hold keys and `973d9fc` handoff); Logi `feature/high-templar-surface` at `17745a3` (on top of `cbdc8f7`).

## 3. Reasoning behind the main decisions
- **Fail closed on unknown protection.** A password in a browser field is worse than one extra copy-only take. The cost is limited to cases where UIA gave no answer.
- **One gate per layer, not one global lock.** The endpoint gate guards state, the connection lock guards wire order, and the insertion gate guards clipboard plus keystrokes, so none of them holds across a slow external call except the insertion gate, which must.
- **Fixtures are generated by the real host**, not hand written, so the host is the source of truth and the Logi parser tests fail when the host shape changes and the fixtures are regenerated.
- **Production composition is tested** by moving the registrations out of the WinUI project, so a missing registration fails a unit test instead of surfacing in use.
- **Disproved nothing** because every reproduced item had a failing test or a code path behind it; items I could not reproduce are listed in section 4 as not done, not as disproven.

## 4. Not done / still unverified
- Owner decisions: all five are now decided and implemented (section 2d). Still open after the freeze: real partial transcription (Parakeet/Silero), publishing provider capacity on the pipe, and editing the new caps in Settings.
- Physical checks remain: tray Quit, browser password field refusal live, F9 hold-to-talk, late paste timing, and all Logi hardware items.
- The repo-intelligence index does not cover the 2.0 worktree, so no index search was run for this work.
- The surface path does not write to the transaction log; hold during Arming drops audio; UIA3 apartment behaviour is unverified.

## 5. Next
AGY delta-re-reviews the commits in section 2d. If the functional baseline is cleared, AGY owns the native WinUI build; Fable is deferred to an optional light polish pass.
