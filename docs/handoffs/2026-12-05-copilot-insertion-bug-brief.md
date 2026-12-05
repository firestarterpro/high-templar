# Copilot brief: dictated text never reaches Notepad (recurring insertion bug)

Date: 2026-12-05. Branch `feature/winui3-2-0`, observed on commit `160c888`. Written from code reading and git history only. **Nothing here was reproduced, and no code was changed.** Labels used below: **[evidence]** = read in code or logs, **[inference]** = reasoned from code, **[unknown]** = needs a live check.

## 1. Symptom

First Windows test of the WinUI 3 build, 2026-12-05 (owner's PC, Windows 11, new Windows 11 Notepad with the rich-text toolbar, "Plain text" mode):

- Dictated text did not appear in Notepad. Trying quickly, before the Notepad caret stopped blinking, made no difference.
- Notepad contained only text the owner typed by hand ("CVZCXV", 11 characters).
- Command Center was open in **Clean** mode with the status line reading **Ready**. **"Last three takes" was empty.** [evidence: owner screenshots, see section 9]
- The owner says this same failure has come back many times across the prototype and the new build.

**The empty takes panel matters most.** A take whose insertion is held, refused or unconfirmed is still saved, so it would be listed. An empty list means no transcript was saved. Either no take reached the "persist raw text" step (capture, VAD or transcription failed or never ran), or the panel is stale (hypothesis H3). Do not assume this is only a paste problem.

## 2. Pipeline path (new build, `src/`)

| # | Step | Where | Notes |
|---|------|-------|-------|
| 1 | Trigger | `HighTemplar.WinUI/App.xaml.cs` | Ctrl+Alt+Space toggles (`GlobalHotkey`, message-only window thread). Ctrl+Alt+P opens the palette. Hold style uses F9 via `HoldKeyWatcher`, which polls `GetAsyncKeyState` every 15 ms; in Tap style F9 does nothing. The Command Center "Start / stop dictation" button calls the same `ToggleAsync`. |
| 2 | Start + **target capture** | `DictationCoordinator.StartAsync` | `targets.CaptureAsync` runs first and records the **foreground window at that instant**. |
| 3 | Capture | `Windows/WaveInAudioSource.cs` | NAudio `WaveInEvent`, default device (-1), 16 kHz mono, 50 ms buffers, re-chunked to 100 ms frames. |
| 4 | Segmenter (RMS "VAD") | `Engine/Audio/SpeechSegmenter.cs` | Skips the first 400 ms. Voiced if RMS > `260 - 1.7*sensitivity` (110 at the default 88). "Heard" needs 2 consecutive voiced frames. Tap + SilenceStop ends on the first pause (>= 1200 ms plus noise-floor adjustment). `Flush()` returns null if nothing was heard. Silero and energy VADs exist in `Engine/Audio/Vad.cs` and `Speech/` but are **not in this path**. |
| 5 | Too-short guard | `ProcessSegmentAsync` | A segment under 500 ms returns `NothingToInsert/AudioTooShort`. |
| 6 | Transcribe | `RoutingTranscriptionProvider` -> `GroqTranscriptionProvider` | `GroqHttp.SendAsync` throws `ProviderNotConfigured` (non-transient) if `GroqApiKey` is empty. Offline fallback triggers only on rate-limit, timeout, unavailable or network reasons. |
| 7 | Hygiene | `TextHygiene.Check` | Empty or punctuation-only text returns `NothingToInsert`; nothing is saved. |
| 8 | **Raw save** | `ITranscriptStore.SaveAsync` | DPAPI file `%LOCALAPPDATA%\HighTemplar2\transcripts.dat`. This is the first point where a take becomes visible in "Last three takes". |
| 9 | Mode / rewrite | `ModePipeline` | Clean mode makes a second Groq call (`openai/gpt-oss-20b`). On failure the raw text is kept. |
| 10 | Target re-check | `ProcessSegmentAsync` step 6 | `ObserveAsync` + `TargetEvaluator.Evaluate(captured, observed)`. Anything other than None, TargetElevated or TargetUnsupported **holds** the take (`HighTemplarTookFocus`, `TargetWindowChanged`, `TargetControlChanged`, `TargetClosed`, ...). |
| 11 | UIA probe | `WinTargetService.Read` -> `FlaUiaProbe.ReadFocused` | Runs on every capture and observe, on whatever thread calls it. Feeds `IsProtectedField` and `SupportsUiaValue`. |
| 12 | Insertion planner | `Engine/Insertion/Insertion.cs` | Notepad profile = `PlainEditor`, `CtrlV`, `AllowUiaValue=false`, so the plan is `ClipboardPaste` / Ctrl+V. |
| 13 | Clipboard + paste | `Windows/WinInsertionService.cs`, `ClipboardAccess.cs` | `Capture()` -> `TryWrite(text)` (up to 10 `OpenClipboard` retries) -> `SendChord` (one `SendInput` batch: Ctrl down, V down, V up, Ctrl up) **immediately**. The `SendInput` return value is **not checked**. Result is always `Unconfirmed`. There is no restore, so the dictated text stays on the clipboard. |
| 14 | Transaction log | `InsertionTransactionLog` (in memory only) | Added in `c174068`. Listed in the Recovery window. Lost on exit. |
| 15 | Diagnostics | `Persistence/Diagnostics.cs` | JSON lines, identifiers and enums only (no text, no app names). |

## 3. Earlier attempts and what each changed

All in `firestarterpro/high-templar` history plus `HANDOFF-2026-12-0{1,2,4}.md` and `docs/handoffs/`.

| Commit / doc | Date | What it changed | Outcome |
|---|---|---|---|
| `c082d64` POC | 12-01 | First WinForms/WebView2 dictation with `Desktop.Paste`: clipboard paste, with a `TypeUnicode` (`SendInput` KEYEVENTF_UNICODE) fallback. | Pasting was only checked with a self-test fixture (WinForms, Edge textarea), never live dictation into Notepad. Handoff lists "browser and desktop insertion... pending an interactive desktop check". |
| `0f65781` | 12-01 | Silence-triggered dictation, protected stop keys (low-level hook that swallows Space/Enter during processing), guard window. | Added input-hook complexity around the same paste path. |
| `84db3ee` | 12-04 | Removed the `TypeUnicode` fallback ("Notepad received `One,........`: Win11 Notepad kept only part of a VK_PACKET burst"), removed the capture-time clipboard sequence check, gave each failure its own reason, held the result on the status line for 8 s, added a leading space between session segments. | Fixed one cause. **Same commit left a latent bug** (next row). |
| `792abfc` | 12-04 | `Paste` read the clipboard sequence number before `CloseClipboard`; it changes on close, so the "clipboard unchanged" check always failed. Moved the read after close. Added `--paste-test` (`PasteProbe.cs`: opens Notepad, runs real `Desktop.Paste`, prints what arrived). | Probe passed (64 chars into Notepad, focus stayed). **Key finding recorded in `HANDOFF-2026-12-04.md`: the clipboard path had never worked; every earlier success came from the typed fallback.** Dictation itself was not re-run, and the owner had reported the caret losing focus at paste time, which the probe did not show. |
| Phase 2/3 docs (`16d5c6f`, `c8adaec`) | 12-04/05 | Rewrote insertion as a planner (`InsertionPlanner`), `TargetEvaluator` with eight distinct reasons, `ClipboardPolicies`, "Unconfirmed, never Confirmed from queued input". | Unit-tested with fakes only. No Windows run. |
| `805be35` Phase 4 | 12-05 | `WinInsertionService`, `WinTargetService`, `ClipboardAccess`, `Native`. **Not a port of the probe-verified `Desktop.Paste`; new code**, with no fixed restore delay. | Compile-checked only. Handoff: "never run on Windows". |
| `a1bbc18` | 12-05 | UIA insertion path (`FlaUiaProbe.TryInsertIntoEmptyField`), `HoldToTalkController`. | No profile enables `AllowUiaValue`, so paste is still the path. |
| `6e92f85` | 12-05 | Diagnostics view, window-class fallback (`ClassifyWindow`: Notepad -> PlainEditor). | Diagnostics now exists for this investigation. |
| `c174068`, `8ed65bb` | 12-05 | `InsertionTransaction` log and Recovery screen. | Recovery only shows insertions that were *attempted*. |
| `160c888` | 12-05 | First real Windows build, HUD show-without-activation fix, pipe buffering. | Scripted smoke only; **hotkeys, mic, paste and HUD focus were "not checkable by script"**. |

**Pattern:** every fix was verified in isolation (self-test, `--paste-test`, fakes), and no end-to-end live run (mic -> provider -> insertion into Notepad) has ever been recorded as passing on the new build. The new build also dropped the one verified paste routine.

## 4. Relevant files

- `src/HighTemplar.Engine/Pipeline/DictationCoordinator.cs` (start, target capture, `ProcessSegmentAsync`, the Held branch)
- `src/HighTemplar.Engine/Insertion/Target.cs` (`TargetEvaluator`) and `Insertion.cs` (`InsertionPlanner`, `AppProfiles`, `ClipboardPolicies`)
- `src/HighTemplar.Windows/WinInsertionService.cs`, `WinTargetService.cs`, `ClipboardAccess.cs`, `Native.cs` (`Input` struct is Size=40, `Ki` at offset 8: correct on x64)
- `src/HighTemplar.Windows.Uia/FlaUiaProbe.cs`
- `src/HighTemplar.Windows/WaveInAudioSource.cs`, `Engine/Audio/SpeechSegmenter.cs`
- `src/HighTemplar.Application/Providers/GroqProviders.cs`, `OfflineWhisperProvider.cs` (`RoutingTranscriptionProvider`)
- `src/HighTemplar.Persistence/Settings.cs`, `Migration.cs`, `Storage.cs`, `Diagnostics.cs`, `ServiceCollectionExtensions.cs`
- `src/HighTemplar.ViewModels/ViewModels.cs` (`CommandCenterViewModel`), `src/HighTemplar.WinUI/App.xaml.cs`, `MainWindow.xaml.cs`
- Prototype reference that was probe-verified: `Desktop.cs`, `PasteProbe.cs`, `HANDOFF-2026-12-04.md`

## 5. Diagnostics and logs

- **Diagnostics view:** press Ctrl+Alt+P and choose "Open diagnostics", or tray icon -> Diagnostics. Toggle "problems only". Rows are plain language ("Transcription by Groq, 0 retries (ProviderNotConfigured)", "Destination check: High Templar itself has focus...", "Insertion Unconfirmed via ClipboardPaste into PlainEditor").
- **Logs folder:** `%LOCALAPPDATA%\HighTemplar2\logs\diagnostics-YYYYMMDD.jsonl` (the date is **UTC**; rotates at 5 MB). The view has an "Open logs folder" button. Events carry no text, audio or app names, so they are safe to paste into the issue.
- **State folder:** `%LOCALAPPDATA%\HighTemplar2\` (`settings.dat`, `transcripts.dat`, `migration.json`). Do **not** post `.dat` files; they hold the DPAPI-protected API key and transcripts. Whether `settings.dat` and `migration.json` exist is itself a useful, non-secret fact.
- **Not logged today** (add, then re-run): which window handle and process name was captured at start vs observed at insertion, `SendInput` return value, microphone peak RMS and frame count, and the segmenter's decision (heard / not heard). Keep these as enums, numbers and booleans, never text.

## 6. Ranked hypotheses

Ranked by how well each explains **both** "no take listed" and "nothing in Notepad". Probabilities are my estimates from code reading only.

### H1 (about 40%): no Groq key, so every take fails at transcription
- **[evidence]** `PrototypeStateMigrator` is registered in DI but **never called** anywhere (`grep` finds only its definition and registration). The 2.0 state root `%LOCALAPPDATA%\HighTemplar2\` starts empty, so `GroqApiKey` is `""`.
- **[evidence]** Settings has no key field (`SettingsViewModel` says keys come through a "protected credential flow"; nothing in the WinUI project implements one).
- **[evidence]** `GroqHttp.SendAsync` throws `ProviderNotConfigured` (non-transient, not in the offline-fallback reason list). `ProcessSegmentAsync` returns `Failed` **before the raw save**, so nothing is stored and "Last three takes" stays empty.
- **[evidence]** Nothing in the UI subscribes to `TakeCompleted` or `SessionEnded`, so the failure is silent. The status reads "Ready".
- **Check:** Diagnostics shows `TranscriptionResult ... (ProviderNotConfigured)` and `Take Failed`. `settings.dat` missing or `migration.json` missing.

### H2 (about 25%): the destination captured was High Templar itself, so the take is held, never pasted
- **[evidence]** The only visible control is the Command Center button. Clicking it makes High Templar the foreground window, and `CaptureAsync` records that. At insertion, `Evaluate` returns `HighTemplarTookFocus` (or `TargetWindowChanged` if the owner clicked back into Notepad). Either way the take is **Held** and the text goes to the clipboard only.
- **[inference]** This would fit "tried quickly before the caret stopped blinking" (the owner switched to Notepad after starting). It does not by itself explain the empty takes panel, so it probably stacks with H1 or H3.
- **Check:** Diagnostics shows `Destination check: High Templar itself has focus` or `The destination window changed`, then `Take Held`.
- **Design issue either way:** there is no "capture the previously active app" step, so mouse-started dictation can never work.

### H3 (about 15%): the takes panel is stale, not empty
- **[evidence]** `CommandCenterViewModel` only reloads takes on `RefreshAsync`, called after Start/Stop/Cancel/mode click. `Attach()` follows state changes for the HUD only. A silence-stopped take (hotkey) finishes with no refresh, so "Last three takes" stays empty until another click. The status line also never follows state changes after the first click.
- **Check:** open Recovery (palette -> "Recover a take") or click a mode to force a refresh.

### H4 (about 10%): nothing was heard (no speech detected, or mic returns silence)
- **[inference]** `WaveInEvent` on the default device with the unpackaged app. If Windows microphone privacy for desktop apps is off, the device can deliver zeros with no error, giving `NoSpeechDetected` and no take. A quiet mic may also never exceed RMS 110. A stop under 500 ms gives `AudioTooShort`.
- **Check:** Diagnostics shows `SessionEnded (NoSpeechDetected)` or `AudioTooShort`; add peak RMS logging.

### H5 (about 7%): paste is issued but Notepad ignores it
- **[inference]** `SendInput` fires immediately after the clipboard write with no wait, no check of its return value, no scan codes, and no check that the foreground window still equals the target. New Windows 11 Notepad is a XAML/RichEdit app and can be slower to take focus and to see a changed clipboard. User-held Ctrl/Alt from the toggle chord could also combine with the synthetic keys (Ctrl+Alt+V).
- **Check:** the text is on the clipboard (Win+V, or press Ctrl+V by hand). Insertion row says `Unconfirmed via ClipboardPaste`. Compare with `HighTemplar.exe --paste-test` from the prototype.

### H6 (about 3%): UIA or elevation misclassification
- `FlaUiaProbe` failures return `Known=false` (treated as no evidence), and `IsElevated` returns true if the process cannot be opened, which gives copy-only (`TargetElevated`). Unlikely for a normal Notepad, but check `TargetClass` and the reason code in the log.

## 7. Minimal repro

1. Build and run `src/HighTemplar.WinUI` (Release, win-x64) with a known-good Groq key in `settings.dat` (migrate from the prototype or set it through a debug path).
2. Open Notepad and click into the text area. Leave High Templar in the background.
3. Press **Ctrl+Alt+Space**, say "testing one two three four", then stay quiet for about 2 seconds. Do not click High Templar.
4. Expected: the text appears in Notepad within a few seconds, a take shows in "Last three takes", and Diagnostics shows `TranscriptionResult` OK, `TargetCheck` unchanged, `InsertionResult Unconfirmed via ClipboardPaste into PlainEditor`.
5. Then repeat by clicking the Start button instead of the hotkey: expected today is `HighTemplarTookFocus`/`TargetWindowChanged` (H2).
6. To separate stages, run each with Diagnostics open: first confirm a transcript appears with insertion forced to CopyOnly; then confirm paste works from the Recovery "insert again" button into Notepad.

## 8. Acceptance criteria

1. With a configured key, Ctrl+Alt+Space in Notepad, speak, pause: text lands in Notepad on 10 of 10 consecutive runs (Windows 11 Notepad, plain text mode). Same for hold-to-talk (F9) and for the new Notepad with and without existing text.
2. Starting from the Command Center button or the palette targets the **previously active** app, not High Templar (or refuses with a clear on-screen message). Never a silent hold.
3. A missing Groq key, a failed transcription, no speech, and a held take each show a visible, specific message in the Command Center and HUD. No failure leaves the status at "Ready".
4. "Last three takes" updates after every take without extra clicks, including held and failed-insertion takes (failed transcription may show as a failed row or a status message, but must be visible).
5. Settings has a way to enter or migrate the Groq key (or the migration runs on first launch with the owner's consent), and nothing secret is written to logs or the repo.
6. Diagnostics shows, per take: captured and observed process name class, `SendInput` result, mic peak level, and the segmenter decision. All by enum or number.
7. One automated Windows test or probe (like the old `--paste-test`) runs the **real** `WinInsertionService` against a real Notepad and fails if text does not arrive. It does not use fakes.
8. The result wording stays honest: `Unconfirmed` until proven, with the text always left on the clipboard for recovery.

## 9. Evidence from the owner

Two screenshots were sent in the project thread: the Command Center (Clean mode, "Ready", empty takes list, Notepad beside it with only typed text) and the tray overflow. They also show unrelated windows and the taskbar clock, so they are **not committed to this public repo**. The owner can attach them to the issue by hand if wanted.

## 10. Not done here

No code was changed and nothing was run on Windows. The ranking above is an estimate; the first useful step is to read one Diagnostics view from a failing run, which should confirm or kill H1 to H4 within minutes.

## 11. Addendum: first code fixes (same day, owner agreed the Groq-key lead)

Pushed to the same branch. Cloud-verified only: 334 main + 25 Windows + 5 Speech tests pass. **The WinUI project and the Win32 changes were not compiled or run here; they need the Windows check below.**

| Hypothesis | Change | Where |
|---|---|---|
| H1 no key | One-time read-only prototype migration at startup (`PrototypeStateMigrator`, never touches the original file, leaves a marker). New masked **Groq key** box in Settings, saved only through DPAPI (`ProtectedSettingsStore.SetGroqKey`, blank refused, never read back or logged). A "No Groq key" notice at launch when none is stored and offline is off. | `WinUI/App.xaml.cs`, `SettingsWindow.xaml(.cs)`, `Persistence/Settings.cs` |
| Silent failure | `TakeNotices` gives one sentence per outcome (missing key, bad key, rate limit, no network, no speech, too short, held for each target reason, unconfirmed paste). The Command Center status and the HUD ("Needs attention", 8 s) show it. Sessions that end with no take (no speech, idle stop, lost mic) are explained too. | `ViewModels/TakeNotices.cs`, `ViewModels.cs`, `DictationService` events |
| H3 stale list | The list reloads whenever a take finishes (`TakeFinished` event), not only on clicks. | `CommandCenterViewModel.OnTakeFinishedAsync` |
| H2 wrong target | If High Templar is in front at start (button, palette, hotkey with the Command Center up) the destination is the first real window behind it (`TargetPicker`, pure and tested). At insertion, if High Templar has focus again, focus is handed back to the captured window before pasting. UIA evidence is only read when the window is actually in front. | `Windows/TargetPicker.cs`, `WinTargetService.cs`, `Native.cs` |

**Not changed** (still open): H4 mic level logging, H5 `SendInput` return check and pre-paste wait, the extra diagnostics fields in section 5, and a real-Notepad insertion probe (acceptance 7).
