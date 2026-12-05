# High Templar 2.0: Phase 4 handoff (Windows services, first slice)

Date: 2026-12-05. Branch `feature/winui3-2-0` (draft PR 5).

## Status
Compiles (`net8.0-windows`, `EnableWindowsTargeting`) in the Linux cloud container. **Nothing here has been run on Windows.** All live behavior is for Phase 7, one bounded test at a time with the owner's yes.

## Added: `src/HighTemplar.Windows`
- `WaveInAudioSource` (NAudio.WinMM): 16 kHz mono, 100 ms frames via the pure `FrameChunker`; device lost raises `AudioException(AudioDeviceUnavailable)`.
- `WinTargetService`: captures and observes the foreground window (handle, process, elevation via token, own-process detection, `TargetClass` from `AppProfiles`).
- `WinInsertionService`: obeys `InsertionPlanner`; re-checks the target before input; held targets keep the text on the clipboard; clipboard paste is reported **Unconfirmed**, never Confirmed; no fixed restore delay.
- `ClipboardAccess`: Win32 text read/write with bounded retry; flags non-text content.
- `HoldKeyWatcher`: polling hold-to-talk (press and release events).
- `HudWindowStyle`: non-activating, tool-window extended style for the HUD.

## Tests
`tests/HighTemplar.Windows.Tests`: 2 pass (chunker, hold watcher). Main suite still 224 pass.

## Not done yet (Phase 4 remainder)
- Added after the first slice: focused control key and classic Win32 password-edit detection (ES_PASSWORD) via GetGUIThreadInfo, with a pure tested heuristic (6 Windows tests pass).
- Still open: **browser, UWP and WinUI password fields are NOT detected** (needs UI Automation `IsPassword`), and UIA value writes (`SupportsUiaValue` is never set). Do not ship without UIA.
- Toggle hotkey registration (`RegisterHotKey` needs the WinUI window handle, Phase 5) and a start cue sound.
- Window title in `TargetInfo`.
- The `Continuous` to hands-free mapping still needs owner confirmation.
- Elevation of the target is read through the token; failure to open a process is treated as elevated (copy only), by design.
