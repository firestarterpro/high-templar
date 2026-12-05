# High Templar 2.0: consolidated evidence report (stopping point before Gemini and Fable)

Date: 2026-12-05 (about 2:40 AM Central). Branch `feature/winui3-2-0` at `a2dca92` or later, draft PR 5. Logi Cool J side: draft PR 14 in `firestarterpro/logi-cool-j` (branch `feature/high-templar-surface`).
Evidence labels: **[auto]** run by software on the owner's PC or in the repo; **[owner-run]** the owner did it; **[repo report]** another thread's recorded result; **[unverified]**; **[estimate]**.

## 1. What passed automatically
- **Build [auto]:** `HighTemplar.sln` and `dotnet build src/HighTemplar.WinUI -c Release -r win-x64` build with 0 errors on Windows. Two fixes were needed (HUD show call; `EnableMsixTooling`).
- **Tests [auto]:** 341 main, 27 Windows, 5 speech, all passing. One real Windows-only failure was found and fixed (pipe writes blocked on a slow reader; now 64 KB buffers).
- **App on this PC [auto, scripted]:** starts and stays responsive; a second launch exits cleanly (single instance); the X hides to tray with the process alive; Ctrl+Alt+P opens the palette; palette "Open Settings" works; typing 5 in requests is refused with a message; a bad hold key (`Z9Z`) is refused; a valid cap change saves and survives a reopen; the old Groq key was carried over ("A key is saved").
- **Real dictation [owner-run]:** after the key fix, three takes landed in Notepad. Log: transcription 230 to 490 ms, paste about 25 ms later, all `InsertionUnconfirmed` (normal for a paste).
- **Surface contract against the running app [auto]:** `tools/SurfaceProbe` connected to the real app's pipe and passed 14 of 14: hello with host intents, snapshots for service, session, modes, takes, usage, lens and selection, `mode.list`, ping, `privacy.toggle` with a pushed `view.changed`. Message bodies were never printed. Gaps G1 to G7 from the Logi thread are fixed and documented in `docs/contracts/logi-surface-v1.md` (view shapes, pipe-name hash, privacy intents, toast/failure/stopping events, `mode` field). A new surface now replaces a stale one (found while probing: one stuck client could lock the pipe).
- **Logi side [repo report]:** 14 surface tests (simulator plus real pipe); transport spike against the real engine 30 of 31 (connect plus first lens 147 ms, ping max 8 ms, reconnect 910 ms, no text in logs); the release plugin packs and `logiplugintool verify` passes (not installed). One core test (`RealLayoutPlansEveryKey`) fails on Logi's `master`, unrelated.
- **New diagnostics [auto]:** mic level (loudest, average, speech milliseconds per session) and a check that Windows accepted the paste keystrokes (otherwise the take is copy-only with a message).
- **Local speech comparison [auto, synthetic voice]:** `docs/handoffs/2026-12-05-speech-comparison.md`. Parakeet v3 int8 is about 10x faster on short clips and more accurate on the long clip than the shipped Whisper `base.en`; Silero separates a noise gap that the energy VAD merges.

## 2. What existing hardware evidence satisfied
- **Dialpad dial** sends `ApplyAdjustment` bursts on Plugin Service 6.4.3; the adapter quantizes them. [repo report]
- **116x116 bitmaps and the dynamic folder API** work; recovery after a Plugin Service restart and after sleep is fast. [repo report]
- **Owner's Notepad run** satisfies "dictation lands in a plain editor with the new build". [owner-run]
- Insertion guard evidence from the prototype (Notepad, Word, browsers) still stands as design input but is not re-run on 2.0.

## 3. What remains genuinely unverified
- Tray icon appears and tray **Quit** exits (the icon is not reachable by script).
- Hold-to-talk (F9) in Notepad; Ctrl+Shift+V in Windows Terminal; HUD never steals focus. A gated live insertion test exists (`HT_LIVE=1`) but my one run collided with the owner typing, so it did not run to a result.
- **Browser password field** is refused (the UIA path is unit-covered; no live browser run).
- **End-of-speech timing:** the owner mentioned "the cursor stops" (the blinking Notepad caret). The log shows no failed take (3.1 s, 9.1 s, 8.5 s takes all pasted), so there is nothing to tune yet. [unverified: whether any take pasted late]
- **Real-voice accuracy** of Parakeet and Silero (the comparison used synthetic speech) and the real-microphone level numbers.
- **Logi hardware:** big-dial press; folder persistence across a foreground-app change (highest risk); Dialpad buttons, roller and page buttons inside a folder; characters per tile; whether the Logi service logs anything it should not; the plugin installed against the running app end to end.

## 4. Exactly what the owner must physically do
About **12 to 14 minutes** in total, no repeats needed. Do the High Templar part first.
1. **Tray (about 30 s).** Launch the app. Is the tray icon there? Right-click it, choose Quit. Did the app exit?
2. **Password field (about 30 s).** Click a password box in a browser, press Ctrl+Alt+Space, say a word, pause. Nothing should paste; the window should say it is a password field.
3. **Hold-to-talk (about 45 s).** In Settings set Recording style to Hold and Save. In Notepad hold F9, say a sentence, release. Does it land? (Set it back if you prefer Tap.)
4. **Late paste (about 60 s).** In Notepad dictate three times with different pauses. If any paste is late or missing, tell me its clock time. Then open Diagnostics and copy me the "Microphone:" lines.
5. **Logi Cool J (about 8 to 10 min), from the Logi thread:** run `v2\Install-Plugin.ps1`; start High Templar; map the folder, dial, roller and buttons A to D in Options+. Then (a) dial press, 30 s; (b) folder stays open when you switch apps, 2 min; (c) Dialpad and roller, 1 min; (d) page buttons, 30 s; (e) how many characters fit on a key, 1 min.

## 5. Capability-gated, not blocking release
- Selection **Range**, **Pack cycling**, **Focus Lens**, **Highlight** (`unavailable` until Command Center supports it).
- **Dial press** (Dialpad button A is the required fallback on every page).
- **Parakeet** (experimental; the files and provider exist, but the app does not select it; Groq stays the default and Whisper the offline fallback until you choose).
- **Silero** (proven against synthetic audio; the live end-of-speech segmenter is still the energy-based one).
- **UIA Confirmed paste path** (`AllowUiaValue` is off for every default profile, so paste stays the default).

## 6. Is PR 5 functionally ready for independent Gemini verification?
**Yes, with two stated caveats.** Everything software can establish has passed; what is left is physical observation, and none of it needs a code change in advance. Gemini should verify the contract and build as an independent reviewer, not redesign:
- Conformance of the implementation to `docs/contracts/logi-surface-v1.md` (views, intents, privacy rules, error codes).
- The privacy guarantees: no transcript text in logs, traces or diagnostics (the trace and diagnostics write kinds, names, sizes and enums only).
- The insertion and recovery behavior against the directive's failure cases.
- Caveat 1: Parakeet and Silero are measured but not wired as defaults; Gemini should judge the recommendation, not assume it is shipped.
- Caveat 2: the Logi hardware items and the four owner checks above are still open, so "accepted" waits for them.
- One incident to know about: during scripted UI checks I sent a few keystrokes without confirming focus (guard added). Not a product defect.

## The route from here (owner's plan, 2026-12-05)
1. This report. 2. The owner does the physical steps in section 4 (or tells us to defer them). 3. **Gemini** verifies the finished contract and build as an independent verifier (not a redesign). 4. Findings are reconciled. 5. **Functional freeze.** 6. The owner authorizes **Fable**. 7. Fable beautifies the working product. 8. Final acceptance. 9. Merge PR 5 to `main`.
