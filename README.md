# High Templar / Psionic Speech

High Templar is a Windows tray utility for dictation and text transformation. The visible interface is now the **Psionic Speech** launch console: a frameless .NET 8 host that renders local HTML/CSS/JS in Microsoft Edge WebView2. The dictation engine, hotkey, tray icon, and protected state remain C#.

## Setup

Build with the .NET 8 SDK using `dotnet build -c Release`. The host requires the **Microsoft Edge WebView2 Runtime** (Evergreen). If it is missing, the app offers Microsoft's installer page and exits cleanly.

Run `bin\Release\net8.0-windows\HighTemplar.exe`, open **Settings** (gear), and paste a [Groq API key](https://console.groq.com/keys). OpenAI and offline Whisper are also selectable. This proof of concept uses the models listed in [Groq's Free Plan limits](https://console.groq.com/docs/rate-limits); your account determines quotas.

Focus a text field, press **F9**, speak, then pause for two seconds. Adjust the pause in Settings, or turn off **Stop on silence** and finish with Space or Enter in the original chat. Both stop keys are consumed. Enter protection lasts through processing and defaults to one second after insertion. Press Enter yourself after pasting. If the original field cannot be verified, or Windows rejects insertion, use **Copy** / **Copy transcript**. Shortcut settings offer F1 through F12. Closing the console exits the app; **Alt+F4** hides it to the tray.

## Interface

- Title bar: Dictation, Syntax, Pin (stay on top), Compact, Settings.
- Mode pills: Raw, Clean, Shorthand, Plain English, Formal, Coding, LLM Low Usage, Prompt Builder. Selecting one re-transforms the loaded transcript; cached modes switch instantly.
- Controls: Auto Mode, Learning level, sensitivity slider, recording sounds, emoji, live microphone meter.
- Transcript terminal with Copy, plus a Recent flight log with timestamps, search, per-entry copy, and clear.
- The UI lives in `ui/` and is served to WebView2 from the `psionic.local` virtual host. The bridge is JSON messages: `startDictation`, `stopDictation`, `setMode`, `copyTranscript`, `clearHistory`, and the other settings actions; the engine pushes `onTranscriptUpdate`, `onStatusChange`, `onHistoryUpdate`, `onStateUpdate`, and `onLevelChange`.

## Modes and learning

Choose Raw, Clean, Shorthand, Plain English, Formal, Coding, LLM Low Usage, or Prompt Builder. Selecting a mode pins it. Turn on **Auto Mode** to select from speech cues and previous choices for the current application. Auto falls back to the last mode when cues are unclear.

Use **Pin** and **Compact** for a small recording panel. Settings includes microphone selection, recording sounds, a silence slider, and a send-protection slider. The capture limit is 60 seconds.

**Syntax** explains the voice commands and clears learned syntax. History expires 48 hours after capture. **Clear** removes it immediately. Saved syntax survives history expiry and has its own clear action. Windows current-user DPAPI protects local state under `%LOCALAPPDATA%\High Templar`. Groq receives the recorded audio and relevant vocabulary hints, and receives transcript text and relevant preferences for modes that require transformation. The app does not save audio or collect window titles.

## Verification

Run `HighTemplar.exe --self-test` from a process that redirects standard output and waits for the exit code. The checks use synthetic data and a mock Groq handler. See the handoffs for desktop and live-provider checks.
