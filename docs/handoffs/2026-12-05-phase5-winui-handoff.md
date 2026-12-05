# High Templar 2.0: Phase 5 handoff (WinUI shell, first slice)

Date: 2026-12-05. Branch `feature/winui3-2-0` (draft PR 5).

## What is verified and what is not
- **Verified (automated, Linux cloud):** `HighTemplar.ViewModels` (net8.0) with 6 tests; the full DI container resolving with the real Windows services (`AddHighTemplarWindows`) under `ValidateOnBuild` (1 test in `HighTemplar.Windows.Tests`). Totals: 237 main tests, 8 Windows tests, all passing.
- **Written, NOT compiled anywhere:** `src/HighTemplar.WinUI` (XAML and code-behind). `XamlCompiler.exe` is a Windows tool, so the project cannot build in the cloud. It is deliberately not in `HighTemplar.sln`. **Build it on Windows first:** `dotnet build src/HighTemplar.WinUI -c Release -r win-x64`, and expect small fixes (XAML names, API signatures).
- Nothing has run on Windows yet.

## Design
- All screen behavior lives in `HighTemplar.ViewModels`: `CommandCenterViewModel` (modes, last-three takes, status, usage meter, hud), `HudViewModel` (state to label and visibility), `UsageMeterViewModel` (cap percentages and the cap message), `PaletteViewModel` (filter over modes and actions). Views only forward events and mirror state. Adapters (`DictationControlAdapter`, `TakeActionsAdapter`) connect the view models to the real application services.
- `HighTemplar.Windows` gained `AddHighTemplarWindows(uiaProbe)` and `GlobalHotkey` (message-only window thread, Ctrl+Alt+Space by default, reports when the chord is taken).
- WinUI app: single instance through `AppInstance`, composition root in `App.xaml.cs` (passes `FlaUiaProbe`), Command Center window, passive HUD window (`HudWindowStyle`, always on top, no title bar, `ShowOnTop` so it never takes focus).
- Cap meter: usage bars and a cap message are in the Command Center. **Editing the caps in a Settings page is not built yet** (the data path exists: `DictationSettings.Caps`).

## Not done in Phase 5
- Invocation Palette window (the view model is done and tested; no XAML yet).
- Settings page (caps, clipboard cap, provider choice, mode and prefix list, privacy options).
- Hold-to-talk wiring (`HoldKeyWatcher` exists; the host does not start it yet).
- Tray icon, close-to-tray, start cue sound, transcript recovery screen, diagnostics view.
- Window title in `TargetInfo`; UIA value writes; `InsertionTransaction` emission; `ITranscriptHistoryStore` on the transcript store.

## Owner-only checks (after the Windows build compiles)
One bounded run: launch, toggle by hotkey, confirm the HUD does not steal focus, dictate one phrase into Notepad, confirm the take appears and the cap meter moves. Then one browser password field to confirm it is refused.
