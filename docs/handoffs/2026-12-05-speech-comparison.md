# Local speech comparison on the owner's PC (2026-12-05)

Tool: `tools/SpeechBench` (not in the solution). Run: `dotnet run --project tools/SpeechBench -c Release -- <models folder> <Offline folder>`. Models live in `models/` (untracked): `silero/silero_vad.onnx` (2.2 MB, snakers4/silero-vad), `parakeet/` (sherpa-onnx `nemo-parakeet-tdt-0.6b-v3-int8`, 487 MB archive).
Audio is Windows SAPI synthetic speech (David voice), so it is reproducible and private. **It does not measure accuracy on the owner's own voice.** Evidence label: [measured, synthetic audio, this PC, CPU only, no NVIDIA GPU].

## Transcription
| Clip (audio) | Engine | First call | Repeat | WER | Project terms |
|---|---|---|---|---|---|
| short (2.3 s) | Whisper base.en (shipped exe) | 2667 ms | 1892 ms | 0% | 1/1 |
| short | Parakeet v3 int8 | 7377 ms (model load) | 177 ms | 0% | 1/1 |
| names (6.6 s) | Whisper | 2499 | 2331 | 16% | 2/5 |
| names | Parakeet | 478 | 479 | 26% | 3/5 |
| long (19.2 s) | Whisper | 2940 | 3477 | 4% | 3/4 |
| long | Parakeet | 1244 | 1409 | 0% | 4/4 |

- Parakeet repeat latency is roughly 0.07x real time on this CPU and almost flat for short clips; the shipped Whisper path starts a process per call, so it costs about 2 to 3.5 s even for a 2 s clip.
- Cost: Parakeet resident memory about 1.3 to 1.5 GB after load, and a one-time ~7 s load. Load it once at app start or first use, keep it warm.
- Both mishear invented names (Logi Cool J, Psionic Storm). Neither takes vocabulary hints. The glossary and correction layer, not the engine, fixes those.
- Recommendation: make Parakeet v3 the **offline engine behind a setting** (default stays Groq cloud; offline fallback uses Parakeet when its files exist, Whisper otherwise). Real-voice accuracy still needs one owner check.

## Voice activity (9.8 s clip: speech, a 2 s noise gap at low amplitude, speech)
- True speech about 1500 to 3820 ms and 5820 to 8790 ms.
- Energy VAD: 1540-3110 and 3730-8090. It merged the noise gap into speech.
- Silero: 1552-3152 and 5840-8144 (140 ms to run). It separated the noise gap correctly.
- Recommendation: Silero for cutting audio before transcription once a real-voice check passes. The live segmenter that decides end-of-speech is still the RMS segmenter; swapping it is a separate, owner-observed change.

## Alternatives checked (web research, secondary sources that disagree on exact numbers)
Whisper large-v3-turbo (broader languages, slower, worse English WER), Canary-Qwen 2.5B (best English WER but needs an NVIDIA GPU: not usable here).
