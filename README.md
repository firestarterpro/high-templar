# High Templar / Psionic Speech

High Templar is a Windows tray utility for dictation and text transformation. The visible interface is the **Psionic Speech** launch console: a frameless .NET 8 host that renders local HTML/CSS/JS in Microsoft Edge WebView2. The dictation engine, hotkey, tray icon, and protected state remain C#.

## Setup

Build with the .NET 8 SDK using `dotnet build -c Release` or run directly from `bin\Debug\net8.0-windows\`. The host requires the **Microsoft Edge WebView2 Runtime** (Evergreen). If it is missing, the app shows a clean installer prompt and exits gracefully.

Run `HighTemplar.exe`, open **Settings** (gear icon, centered top), and paste a [Groq API key](https://console.groq.com/keys). OpenAI and offline Whisper are also selectable. This proof of concept uses the models listed in [Groq's Free Plan limits](https://console.groq.com/docs/rate-limits); your account determines quotas.

## Interface

- **Title bar**: `PSIONIC SPEECH` with templar emblem, left-aligned; top-control row right of brand: **Dictation**, **Syntax**, **Pin** (stay on top), **View** (cycle Normal → Compact → Mini → Transcript), **Logs** (toggle flight log), **Gear** (settings).
- **Mode pills** (single line, 6 plates): **Coding** (blue accent), **Prompt Builder** (purple accent), **Default** (merged Raw+Clean), **Shorthand**, **Formal**, **LLM Low Usage**. 13 px labels. Disabled during recording/processing. Clicking with no loaded transcript shows toast "Mode set — dictate to apply it".
- **Flame bar** (hero row): Animated fire meter with rising flame tongues, sparks, curling wisps, and pixel crust. Visible even at idle. Left of record button; status block on the right.
- **Record button**: Templar emblem with `REC` beneath. Starts/stops continuous listening (F9 also works). Emblem animates when active.
- **Controls row** (right side): Auto Mode button, **Sensitivity** slider (0–100, calibrated at 88%), **Sound** toggle, **Emoji** toggle, **Status** ("Ready · F9 to dictate"), timer + word count.
- **Transcript**: Single-line textarea that expands as you speak. Max ~170 px height; app footer always visible without scrolling.
- **Mini mixer** (Settings desk): Five slider channels — Sensitivity, Pause before phrase close, Hard end limit, Idle stop, Enter guard — with live value readouts. Learning level selector (Off/Low/Med/High).
- **Logs panel**: Collapsed by default, shows `LOGS (n)` in nav. Inline panel below transcript when expanded. Search, per-entry Copy, Clear (double-confirm).
- **Mini view**: Compact button bar with Record, Pin, Copy, View toggle — for quick access when window is minimized/restored.
- **Settings modal**: Full studio mixer + provider/key/device + Continuous listening toggle + learning level. DPAPI-protected per-user state under `%LOCALAPPDATA%\High Templar`. "Continuous listening" keeps the mic open across phrases; F9 or "stop listening" ends the session.
- **Syntax modal**: Voice command reference + learned syntax count. Clear learned syntax action.

## Views (cycle with View button / mini View button)

| View | Size | Description |
|------|------|-------------|
| **NORMAL** | 1120×920 (clamped to working area) | Full UI with all panels, flame bar, mode grid, controls, transcript |
| **COMPACT** | 520×300 | Mode pills + flame + record button only; logs, controls, transcript hidden |
| **MINI** | 380×118 | Mini bar only: Record, Pin, Copy, View toggle |
| **TRANSCRIPT** | 900×640 (approx) | Expanded transcript area; modes/controls/logs hidden; flame simplified |

## Modes and Transformation

Choose from: **Coding**, **Prompt Builder**, **Default** (Raw+Clean combined), **Shorthand**, **Formal**, **LLM Low Usage**. Plain English available to Auto Mode only but not a menu plate. Each mode re-transforms the loaded transcript; cached modes switch instantly. Hover a mode pill for tooltip with description.

- **Auto Mode** (on by default): picks the transformation from what you say, the app you are in, and your previous choices. Turn off to lock the selected plate.
- **Hover tooltips** on all mode pills, buttons, and slider labels explain the purpose.

## Timing Desk (in Settings)

Adjust these per-user sliders, saved via DPAPI:

| Slider | Range | Description |
|--------|-------|-------------|
| **Sensitivity** | 0–100 | Higher = picks up softer speech; also more room noise. Calibrated at 88%. |
| **Pause** | 0.8–3 s | Silence allowed before the current phrase closes. Engine adapts upward in noisy rooms. |
| **Hard End** | 10–55 s | Longest a single phrase may run before it is sent for transcription, even mid-sentence. |
| **Idle Stop** | 15–120 s | End the listening session after this much total silence. |
| **Guard** | 0–3 s | Keep Enter blocked after insertion, so a stray keypress cannot send early. |
| **Learning** | Off/Low/Med/High | How readily the app remembers vocabulary, corrections, and per-app modes. |

## Continuous Listening

New: the microphone stays open across phrases. On a natural pause, a segment is finalized and a new one opens automatically (adaptive hangover based on noise floor). Explicit F9 or saying "stop listening" ends the full session. One-shot mode (off) still works as before — F9 starts, silence after `PauseMs` finishes.

## Bridge Messages (JS ↔ C#)

**JS → C#**: `startDictation`, `stopDictation`, `setMode`, `copyTranscript`, `clearHistory`, `selectHistory`, `setAuto`, `setLearning`, `setSound`, `setEmoji`, `setPinned`, `setContinuous`, `setView`, `setTiming`, `setSensitivity`, `openSettings`, `dragStart`/`dragMove`/`dragEnd`

**C# → JS**: `onStateUpdate`, `onTranscriptUpdate`, `onStatusChange`, `onHistoryUpdate`, `onLevelChange`, `onViewUpdate`

## Verification

Run `HighTemplar.exe --self-test` from a process that redirects standard output and waits for exit code. All 7 checks pass (exit 0). Uses synthetic data and a mock Groq handler.

## Files & Build

- **Source**: `C:\Templar Archives\Forge\High Templar\`
- **Executable**: `bin\Debug\net8.0-windows\HighTemplar.exe` (also Release)
- **UI**: `ui/index.html`, `ui/styles.css`, `ui/app.js` — served to WebView2 from virtual host `psionic.local`
- **Engine**: `MainWindow.cs`, `State.cs`, `Microphone.cs`, `Groq.cs`, `Verification.cs`, `Program.cs`
- **Assets**: `Assets/templar.png` (emblem, 47,461 bytes), `Assets/templar.ico` (app icon), `Assets/start.wav`/`Assets/stop.wav` (cue sounds)
- **Project**: `HighTemplar.csproj` — Microsoft.Web.WebView2 1.0.4370.26, NAudio.WinMM, `<UseWPF>true</UseWPF>` for `System.Windows.Automation`
- **Git**: `main` branch, remote `firestarterpro/high-templar`. Uncommitted changes since `39607a8`: `MainWindow.cs`, `Microphone.cs`, `State.cs`, `ui/app.js`, `ui/index.html`, `ui/styles.css`, plus restored `Assets/templar.png` and `ui/templar.png`.

## Recycle Bin Cleanup

Removed or obsoleted files (moved to recycle bin / noted):

- `ember.jpg` — replaced by live flame canvas
- `deck.jpg` — replaced by live flame canvas
- `google.css` — removed (no longer needed)
- `Geist TTFs` — removed (no longer used)
- Old `ui/templar.png` duplicates — current is the restored Recycle Bin original

## Whisper Offline & Portable Builds

- `bin\Release\PsionicSpeechOffline\Offline` contains the Whisper native runtime (`ggml-base.dll`, `ggml-cpu.dll`, `whisper.dll`, `whisper-cli.exe`, `WHISPER-LICENSE.txt`, `ggml-base.en.bin`). When **Offline Whisper** is selected in Settings the app uses these libraries for local English transcription without an internet connection.
- `bin\Release\PsionicSpeechPortable` contains a standalone `HighTemplar.exe` together with `START-HERE.txt`. This portable build can be copied to any directory and run without installation; it uses the same DPAPI‑protected state under `%LOCALAPPDATA%\High Templar`. Both folders are preserved at each build and will not be cleaned by the MSBuild pipeline.
