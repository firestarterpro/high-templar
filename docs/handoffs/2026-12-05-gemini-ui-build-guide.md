# Gemini UI build guide (condensed relay)

Date: 2026-12-05. Condensed by the coordinator from Gemini's UI build guide; the owner may paste the original. Where this and the owner's Claude build handoff differ, the owner's handoff wins on scope (it adds the Logi Cool J companion surfaces and a full cohesive experience).

## Boundaries
- Work in `src/HighTemplar.WinUI` only. Do not touch Engine, Application, Persistence, Windows, Windows.Uia or Logi engine logic. Keep ViewModels contracts; add read-only display helpers only.
- The repo is public: never commit copyrighted or private game art (Science Facility). Use original XAML Path geometry and Segoe Fluent Icons. Optional local art/audio may load from `%LOCALAPPDATA%\HighTemplar2\Assets\` with a fallback.
- Unpackaged WinUI 3 (WindowsAppSDK 1.6). Solution build and WinUI Release win-x64 must both be 0 errors, 0 warnings.

## Tokens (`Themes/PsionicTokens.xaml`, merged after XamlControlsResources, RequestedTheme Dark)
- Void #0A0D12, Panel #121722, Elevated #182030, Hairline #253248. Text #F1F5F9 / #94A3B8 / #64748B.
- States: Listening cyan #38BDF8 (Arming, Listening, Segmenting); Processing amber #F59E0B (Transcribing, Transforming, Inserting); Confirmed emerald #10B981; Attention crimson #EF4444 (Failed, protected refusal, cap reached).
- The owner's handoff asks for violet/cyan: add a violet accent and keep the state colors.
- Fonts: Segoe UI Variable Text/Display; Cascadia Mono or Consolas for timestamps, mode ids, shortcut badges, percentages. 4 px grid (8/12/16/24); radii 8 cards, 6 buttons/inputs, 4 pills.

## Surfaces
- **HUD (priority 1):** keep `HudWindowStyle.Apply` (NOACTIVATE|TOOLWINDOW) and `AppWindow.Show(false)`. Pill about 320x52 (auto width to 420), 1 px state-colored hairline, state dot/ring left, bold 13 label, 12 secondary notice with ellipsis. Top-center of primary work area, DPI-safe.
- **Command Center:** 920x640 (min 760x520), custom dark title bar with drag region. Header: live state pill, Start/Stop primary, Cancel while active; right side buttons Palette (Ctrl+Alt+P), Recovery, Diagnostics, Settings. Inline banner for `vm.Status`. Modes grouped Core (Logi 1-6) versus spoken-prefix, with prefix pill and clipboard badge. Last three takes as cards (slot badge, mono time, mode pill, transform and insertion pills: Confirmed, Unconfirmed, Refused, Protected). Protected takes show a lock and "••• Protected field", Insert again disabled, Copy explicit. Footer meters Audio, Tokens, Requests (mono percentages, amber Warn, crimson AtCap) plus `Usage.Summary`.
- **Palette:** centered 540x380, not resizable, borderless, 1 px hairline, autofocus, Esc hides, Up/Down, Enter, Kind badge per row.
- **Recovery:** Stored Takes and Recent Insertion Attempts, protected masking, actions Copy, Copy raw, Insert again, Copy attempt text, Refresh.
- **Settings:** cards Groq API Key, Dictation and Hotkeys, Daily Caps; error banner; note on allowed hold keys (F1-F24, Pause, ScrollLock, Insert, Home, End, PageUp, PageDown, CapsLock).
- **Diagnostics:** copyable mono summary in a scroll card, Copy Diagnostics button.

## Order
Tokens, HUD, Command Center, Palette, Recovery/Settings/Diagnostics, Release build and tests.
