# Third-party notices

## Handy (cjpais/handy), MIT
No Handy source code has been copied into this repository as of 2026-12-05. The design ideas used (separate VAD stage, transaction-style
insertion, local recoverable history, per-provider vocabulary) come from Handy's public documentation. The Silero and Parakeet code
here was written for this project against the public model interfaces. If Handy code is ever copied, list each file here with Handy's
MIT notice, and keep Handy's name, logo and brand assets out. Revisit before any public release.

## Silero VAD (snakers4/silero-vad), MIT
The model file is not in the repository. `HighTemplar.Speech` loads a local copy supplied by the owner (`SileroVadOptions.ModelPath`).

## sherpa-onnx (k2-fsa), Apache-2.0, and ONNX Runtime (Microsoft), MIT
NuGet dependencies of `HighTemplar.Speech`. Parakeet model files are not in the repository; the owner installs them locally.
