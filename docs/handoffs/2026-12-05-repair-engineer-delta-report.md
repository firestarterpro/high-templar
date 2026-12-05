# High Templar 2.0: repair engineer delta report

Date: 2026-12-05. Role: repair engineer (not final verifier, not visual designer). No UI or visual work was done.

## 0. Where things stand

| Repo | Branch | Commit | PR |
|---|---|---|---|
| firestarterpro/high-templar | `repair/functional-2026-12-05` (based on `feature/winui3-2-0` at `63732ba`) | `3c312e2` AGY first-pass fixes, `49372bb` repair pass, plus this handoff commit | draft PR 5 is `feature/winui3-2-0`; the repair branch is a separate draft PR into it |
| firestarterpro/logi-cool-j | `feature/high-templar-surface` | `83230b3` (on top of `bb6d8bc`) | draft PR 14 |

Checkpoint (all run on this PC, [auto]): `HighTemplar.sln` builds with 0 errors and 0 warnings; main tests 364/364; Windows tests 37/37; speech tests 5/5; `dotnet build src/HighTemplar.WinUI -c Release -r win-x64` clean. Logi surface tests 21/21. Logi core has one failure, `PlanningTests.RealLayoutPlansEveryKey`, which also fails on Logi `master` (unrelated, already known).

**AGY pass 2 was not found.** Only the pass-1 file (`2026-12-05-gemini-verification-findings.md`, findings F1 to F3) is in the repo. The owner was asked for pass 2 and has not replied. The defect list below is therefore: AGY F1 to F3 (reconciled by name) plus defects I reproduced myself from code review and runtime tests, numbered R1 to R14. If pass 2 contains a finding that is not covered here, it is not reconciled.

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

## 3. Reasoning behind the main decisions
- **Fail closed on unknown protection.** A password in a browser field is worse than one extra copy-only take. The cost is limited to cases where UIA gave no answer.
- **One gate per layer, not one global lock.** The endpoint gate guards state, the connection lock guards wire order, and the insertion gate guards clipboard plus keystrokes, so none of them holds across a slow external call except the insertion gate, which must.
- **Fixtures are generated by the real host**, not hand written, so the host is the source of truth and the Logi parser tests fail when the host shape changes and the fixtures are regenerated.
- **Production composition is tested** by moving the registrations out of the WinUI project, so a missing registration fails a unit test instead of surfacing in use.
- **Disproved nothing** because every reproduced item had a failing test or a code path behind it; items I could not reproduce are listed in section 4 as not done, not as disproven.

## 4. Not done / still unverified
- AGY pass 2 is not reconciled (not found).
- Physical checks remain: tray Quit, browser password field refusal live, F9 hold-to-talk, late paste timing, and all Logi hardware items.
- The repo-intelligence index does not cover the 2.0 worktree, so no index search was run for this work.
- The surface path does not write to the transaction log; hold during Arming drops audio; UIA3 apartment behaviour is unverified.

## 5. Next
AGY re-reviews this branch. If the functional baseline is cleared, AGY owns the native WinUI build; Fable is deferred to an optional light polish pass.
