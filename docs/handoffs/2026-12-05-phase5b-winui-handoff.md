# High Templar 2.0: Phase 5 completion handoff (Windows-side)

Date: 2026-12-05. Branch `feature/winui3-2-0` (draft PR 5). Follows `2026-12-05-phase5-winui-handoff.md`.

## Verified (Linux cloud, automated)
- Main suite 271 passing (includes the generic-layer thread's tests), Windows suite 19 passing, `HighTemplar.sln` builds with 0 errors.
- **Written, NOT compiled anywhere:** the WinUI project (`PaletteWindow`, `SettingsWindow`, `RecoveryWindow`, rewritten `App.xaml.cs`, csproj asset copy). Same rule as before: `dotnet build src/HighTemplar.WinUI -c Release -r win-x64` on Windows first and expect small XAML/API fixes.
- **Compiled, never run on Windows:** `TrayIcon` (Shell_NotifyIcon, own message window thread), `CuePlayer` (winmm PlaySound), `FlaUiaProbe.TryInsertIntoEmptyField`.

## Built
- `SettingsViewModel` + `ISettingsEditor` + `SettingsEditorAdapter` (over `ProtectedSettingsStore.Update`): editable caps (tokens, requests, audio seconds, clipboard excerpt tokens, warn percent), recording style, clipboard policy, offline, sounds, auto mode. Out-of-range values are **refused with messages, never clamped**. The API key is deliberately not on this page.
- `PaletteViewModel.ExecuteAsync`: modes, toggle, cancel, copy/insert last take, open settings and recovery (via `Navigate`). Ctrl+Alt+P opens it; it hides before acting so the previous app has focus.
- `RecoveryViewModel`: lists takes whose insertion is not Confirmed (Unconfirmed, Held, CopiedOnly, Failed, Refused, NotAttempted) with copy, copy raw, insert again. **Limit:** it only sees the last three takes (`RecentTranscripts.Capacity`). Longer history needs `ITranscriptHistoryStore` on the transcript store (still open).
- `TrayViewModel` (menu content, close-to-tray rule) and `TrayIcon` (left click opens, right click menu, Quit exits; the X hides to tray).
- `HoldToTalkController` + `KeyNames`: hold key from the stored shortcut (default F9) drives `HoldStartAsync/HoldStopAsync` in strict order; active only when Recording style is Hold. In Tap style F9 does nothing; the toggle chord is Ctrl+Alt+Space.
- `IDictationControl.StateChanged` (default no-op) and `DictationService.StateChanged`; `CommandCenterViewModel.Attach()` keeps the HUD truthful for hold release and silence stop. Start/stop cues play from state changes when Sounds is on.
- **UIA into insertion:** `IUiaInserter` (implemented by `FlaUiaProbe`). Only writes a writable ValuePattern that is **empty and not a password**, then reads back; that is the only path that reports Confirmed. A non-empty field, failure or no inserter falls back to Ctrl+V paste (Unconfirmed). It applies only to profiles with `AllowUiaValue = true` (none of the defaults set it yet, so paste remains the default until a live check proves a target).
- `TargetInfo.WindowTitle` (read with GetWindowText; evidence only, not in diagnostics).

## Owner checks on Windows (one bounded run each, with your yes)
1. Build the WinUI project; paste me the XAML errors if any.
2. Launch: tray icon appears, X hides to tray, tray Quit exits. HUD does not steal focus.
3. Ctrl+Alt+Space toggles dictation; Ctrl+Alt+P opens the palette, Enter on a mode switches it.
4. Settings: change a cap, Save, reopen, meter reflects it; type 5 in requests and confirm it is refused.
5. Set Recording style to Hold, hold F9 in Notepad, release, confirm text lands.
6. Browser password field is refused (UIA IsPassword).
7. Optional: mark one app `AllowUiaValue` and confirm an empty field reports Confirmed.

## Still open
- `ITranscriptHistoryStore` on the store (recovery beyond three takes), `InsertionTransaction` emission, per-app profiles editor, diagnostics view, the shortcut picker in Settings (the key is stored but only editable through the file today), `Continuous` to hands-free confirmation.
- Phase 6 (Logi transport spike and endpoint) and the context/research/PowerMode layer belong to other threads.

## Addendum (same day): diagnostics, shortcut picker, window-class compatibility
- **Diagnostics view:** `DiagnosticsReader` (Persistence; reads the JSONL back newest first, skips damaged lines, never throws), `DiagnosticsViewModel` (plain-language rows, problem flags, summary), `DiagnosticsWindow` (XAML, uncompiled) with a problems-only toggle and Open logs folder. Reachable from the palette and the tray. Events hold identifiers and enums only, so nothing private is shown.
- **Shortcut picker:** a text box in Settings, validated by `KeyNames` (F1 to F24, letter or digit, Pause, Insert, Home, and a few more). A bad value is refused with a message. `SettingsViewModel.Saved` makes the host rebind the hold key at once, no restart.
- **Target compatibility:** `ControlHeuristics.ClassifyWindow` gives a fallback `TargetClass` from the top-level window class when no app profile matches the process (Windows Terminal, console host, mintty, PuTTY, Notepad, Word, Chromium and Firefox hosts). The main effect is the right terminal paste chord for unlisted shells.
- Tests: 282 main, 22 Windows, all passing.
- Waiting on the other thread: `ITranscriptHistoryStore` and `InsertionTransaction` emission. Wire recovery beyond three takes into `RecoveryViewModel` once pushed.
- Owner check additions: Settings shortcut change takes effect immediately; a take in Windows Terminal pastes with Ctrl+Shift+V; Diagnostics shows the last take.

## Addendum 2: recovery wired to the transaction log
`RecoveryViewModel` now also lists this session's `InsertionTransaction`s that need recovery (held, refused, unconfirmed, failed), with a copy action that goes through `IInsertionService.CopyAsync` (no key input). Text stays in memory only. Persisted takes are still limited to the last three by `RecentTranscripts.Capacity`; widening that window is an Engine decision for the other thread (the history store now supports retention). Tests: 315 main, 22 Windows.

## Addendum 3: first Windows build and scripted smoke (2026-12-05, Windows PC)
- **Built.** `dotnet build src/HighTemplar.WinUI -c Release -r win-x64` now succeeds (XAML compiles), and `HighTemplar.sln` builds with 0 errors. Two fixes were needed:
  - `HudWindow.xaml.cs`: `AppWindow.ShowOnTop()` does not exist in Windows App SDK 1.6; now `AppWindow.Show(false)` (shows without activating).
  - `HighTemplar.WinUI.csproj`: added `<EnableMsixTooling>true</EnableMsixTooling>`. Without it the PRI step looks for a Visual Studio-only task DLL and fails on a machine with only the .NET SDK.
- **Tests.** One real Windows failure: `SurfacePipeTests.Hello_lens_and_a_pushed_change_round_trip_over_a_current_user_pipe` timed out. Cause: the pipe server used the default (unbuffered on Windows) pipe, so a pushed event blocked on the write gate until the client read it, stalling `NotifyChangedAsync`. Fixed by giving `SurfacePipeServer` 64 KB in/out buffers. Now 315 main + 22 Windows, all passing.
- **Scripted smoke (launched the Release exe).** Process starts, stays up, UI thread responsive, main window title "High Templar: Psionic Storm". A second launch exits with code 0 and leaves the first running (single instance works). `CloseMainWindow` leaves the process alive (close hides to tray). The app was then stopped. Not checkable by script: tray icon visibility, HUD focus behavior, hotkeys, microphone, paste, and the password-field refusal.
- Note: a standing PowerShell child enumerating windows from a script block hung; avoid `EnumWindows` callbacks from PowerShell in smoke scripts.
