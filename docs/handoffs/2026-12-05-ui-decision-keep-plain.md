# UI decision: keep the plain WinUI app (option B)

Date: 2026-12-05. Owner decision, in the project thread: "b".

## Decision
Keep the current plain WinUI app as it is. No Psionic restyle, no old-prototype port, no Logi key-face restyle in this pass.

## Why
The owner rejected the violet/cyan theme, then weighed porting the old prototype look (about 3 h for Command Center and HUD, about 5.25 h everywhere) against keeping the plain app (about 0.5 h) and chose to keep the plain app.

## State of this branch
- `ui/native-psionic-2026-12-05` holds docs only: the design brief, the condensed Gemini guide, the build plan, and this note. Nothing in `src` is committed by this branch.
- The owner's own uncommitted edits in the working tree (`App.xaml`, `HudWindow.xaml(.cs)`, `Transcript.cs`, `RecentTranscripts.cs`) are theirs and were left untouched. They are not committed here.
- Untracked, unreferenced draft files from the withdrawn plan: `src/HighTemplar.WinUI/Themes/`, `Controls/`, `Psionic.cs`. Not committed.
- Mockups were kept local and not committed.
- Both repos were still PUBLIC when checked; no licensed assets were copied into either.

## If the look is revisited
- Option C: old molten-orange look on Command Center and HUD only (about 3 h). Option A: everywhere plus Logi faces (about 5.25 h). The old prototype UI is in `ui/`. Web fonts need a one-time conversion to TTF. The old flame waveform needs a microphone-level feed the frozen engine does not expose; do not fake it.
- Take summaries have no protected flag; the owner's `Transcript.cs` edit adds one.
