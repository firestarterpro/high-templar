# Psionic UI build plan (proposal, awaiting owner approval)

Date: 2026-12-05. Branch `ui/native-psionic-2026-12-05`, cut from `feature/winui3-2-0` at `713948c` (contains the frozen functional checkpoint `a1b25cc`). Design decisions: `2026-12-05-psionic-design-brief.md`. Surface detail: `2026-12-05-gemini-ui-build-guide.md`. Mockups were shared in the project thread and are kept local (not committed).

## Phases (priority order from the owner)
1. **Tokens and shared palette (~30 min).** `src/HighTemplar.WinUI/Themes/PsionicTokens.xaml` and `PsionicStyles.xaml` merged in `App.xaml` (RequestedTheme Dark, violet accent plumbing). Logi side: `PsionicPalette.cs` in `LogiCoolJ.Surface` with the same hex values. One palette-equality test per repo.
2. **Logi key faces (~1.5 h).** Rewrite `v2/src/LogiCoolJPlugin/HighTemplar/FaceRenderer.cs` in a Logi worktree for PR 14: chamfered 116x116 tiles, violet active tile, selected and in-range lens tiles, word badges, protected tile (lock, masked metadata only). `TileFace` and the pipe schema do not change. Renderer tests read pixels.
3. **Storm HUD (~1 h).** `Controls/StormOrb` (a distinct shape per state), pill with a hairline in the state colour, notice line. Keep `HudWindowStyle`, `AppWindow.Show(false)`, top-centre DPI-safe placement.
4. **Command Center (~2 h).** Nav rail, custom title bar, header (state, Start/Stop, Cancel while active), pages as UserControls: Console, Recover, Diagnostics, Settings. Console: mode cards (Core versus spoken prefix, clipboard badge), take cards with outcome pills, usage meters. The separate Settings, Recovery and Diagnostics windows are removed; `App.xaml.cs` navigates the main window instead.
5. **Invocation Palette (~45 min).** Borderless 540x380, kind badge per row, hides on focus loss.
6. **Recover, Settings, Diagnostics (~1.5 h).** Recover masks protected attempts. Settings shows per-minute and per-hour caps as display only. Diagnostics has a copyable mono summary.
7. **Checkpoint (~1 h).** Solution build, WinUI Release win-x64, affected suites once, launch, local screenshots, update this handoff with a Sonnet cleanup brief, push, stop.

## Shared tokens
Hex values live in the design brief. WinUI reads them from `PsionicTokens.xaml`; Logi reads them from `PsionicPalette.cs`. Each repo has a test that pins the values, so a change in one fails until the other is updated.

## Motion and reduced motion
Orb breathes while listening, an amber arc turns while processing, one emerald flash on Done, failure holds still, nothing animates at idle. When Windows animations are off (`UISettings.AnimationsEnabled`), every animation is replaced by static geometry.

## Accessibility
Keyboard reachable everywhere with a light-violet focus ring; the nav rail is a RadioButton group; AA text contrast; automation names on all controls; state changes announced through live regions; layout follows DPI scale; state never conveyed by colour alone.

## Tests and screenshots
Automated suites run once at the end. Screenshots stay local and are attached in the thread only.

## Out of scope
Engine, provider routing, insertion, clipboard, rate-limit, Dark Swarm and IPC schema changes; faked partial transcript text; game art or audio; Focus Lens; Range Lens beyond the existing capability gate; new Settings behaviour beyond display-only caps.

## Known gap
`TranscriptSummary` has no protected flag, so only the Recover page (via `RecoveryTransaction.IsProtected`) can mark a take protected; elsewhere it reads as Refused. A read-only ViewModel flag would fix this if approved.
