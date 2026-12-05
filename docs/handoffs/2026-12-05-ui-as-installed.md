# Addendum 2026-12-05: what the installed UI actually is

Supersedes the "State of this branch" section of the keep-plain decision where they differ. Owner decision, in the project thread: commit the styled UI.

## Shipped
- Styled Storm HUD: `HudWindow` with `Controls/StormOrb` and the `Themes/PsionicTokens.xaml` and `Themes/PsionicStyles.xaml` dictionaries, merged in `App.xaml` (dark theme).
- The F9 key toggles dictation in Tap mode (hold-to-talk still owns F9 in Hold mode).
- `TranscriptSummary` carries `IsProtected`.
- The main window, Settings, Recovery, Diagnostics and Palette stay the plain WinUI windows (decision B still applies to them).

## Removed
`ConsolePage`, `RecoverPage`, `Meter` and `Pill` were drafts nothing loaded; removed from the tree (still in git history, commit a2825f5).

## Not done
No Logi key-face restyle. No old-prototype port.
