# High Templar

High Templar is a Windows tray utility for dictation and text transformation.

## Setup

Build with the .NET 8 SDK using `dotnet build -c Release`. Run `bin\Release\net8.0-windows\HighTemplar.exe`, open **Settings**, and paste a [Groq API key](https://console.groq.com/keys). This proof of concept uses the models listed in [Groq's Free Plan limits](https://console.groq.com/docs/rate-limits). Your account determines quotas.

Focus a text field, press **F9**, speak, then pause for two seconds. Adjust the pause in Settings, or turn off **Stop on silence** and finish with Space or Enter in the original chat. Both stop keys are consumed. Enter protection lasts through processing and defaults to one second after insertion. Press Enter yourself after pasting. If the original field cannot be verified, or Windows rejects insertion, use **Copy transcript**. Shortcut settings offer F1 through F11. Closing the toolbar leaves the app in the tray.

## Modes and learning

Choose Raw, Clean, Shorthand, Plain English, Formal, Coding, LLM Low Usage, or Prompt Builder. Selecting a mode pins it. Turn on **Auto Mode** to select from speech cues and previous choices for the current application. Auto falls back to the last mode when cues are unclear.

Use **Stay on top** and **Compact** for a small recording panel. Settings includes microphone selection, recording sounds, a silence slider, and a send-protection slider. The capture limit is 60 seconds.

Open **History / Convert** to select the original, save edits, and convert into a different mode. **Paste…** gives you three seconds to focus the destination. **Syntax** lets you teach, pin, edit, scope, and remove preferences. Use an executable's process name without the extension for app scope, for example `msedge`. Save edits to the original transcript to teach corrections. High starts learning early. Medium requires repeated examples, Low accepts explicit teaching, and Off pauses learning.

History expires 48 hours after capture. **Clear History** removes it immediately. Saved syntax survives history expiry and has its own clear action. Windows current-user DPAPI protects local state under `%LOCALAPPDATA%\High Templar`. Groq receives the recorded audio and relevant vocabulary hints, and receives transcript text and relevant preferences for modes that require transformation. The app does not save audio or collect window titles.

## Verification

Run `HighTemplar.exe --self-test` from a process that redirects standard output and waits for the exit code. The checks use synthetic data and a mock Groq handler. See the handoff for desktop and live-provider checks.
