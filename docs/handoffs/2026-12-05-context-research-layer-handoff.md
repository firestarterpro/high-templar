# Context, research and companion layer: handoff (engine side)

Date: 2026-12-05. Branch `feature/winui3-2-0` (draft PR 5). 321 engine tests plus 22 Windows tests plus 5 speech tests pass on Linux (`apt-get install -y dotnet-sdk-8.0`). Nothing here touches the WinUI or Windows projects, and no Gemini code or model id exists.

## What was built

| Area | Where | State |
|---|---|---|
| Project recognition | `Engine/Context/ProjectContext.cs` (`ProjectRecognizer`, `ProjectCatalogSnapshot`, `IProjectCatalog`) | Spoken name, alias, repo, topic, then app; sticky for 10 min. |
| Storage Index feed | `Engine/Context/RegistryImporter.cs`, `Persistence/Glossary.cs` (`ProtectedProjectCatalogStore`, `projects.dat`) | Reads `stacks-attacks/index/sources/proj-*.md` front matter or a snapshot JSON (version 1). Never opens `catalog.sqlite`. Local paths are dropped. |
| Vocabulary | `CatalogVocabularyProvider`, `CompositeVocabularyProvider`, `VocabularyHintMerger` | Not yet wired into the coordinator's `VocabularyHints` (settings still supply them). Wiring is one call to `VocabularyHintMerger.Merge`. |
| Research presets | `Engine/Context/Research.cs` | GitHub, YouTube, Reddit, official/web, plus combinations; spoken detection; `ResearchRouter` sends each source to a retriever. Default `NoResearchSource` reports every source unavailable. |
| Prompt Builder | `Engine/Context/PromptBuilder.cs` (`IPromptBuilder`, `RulePromptBuilder`) | Deterministic. Speech kept verbatim, budgeted context, secrets masked, nothing added for protected targets, says when research was not run. |
| Chunk voice edit | `Engine/Context/ChunkEdit.cs` (`ISelectedChunkEditor`, `TransformChunkEditor`, `UnavailableChunkEditor`) | Derived version only, 64 KiB cap, protected fields refused, invented paths rejected. Default is unavailable. |
| Plumbing | `Engine/Context/Plumbing.cs` | `ICredentialProvider` (Spawning Pool/Arbiter plug in; env-var provider for dev), `IOrchestrationProvider` (Dark Swarm, default no-op), `IUsageReporter` (Observatory) plus `MeteringUsageReporter` that feeds the existing caps. |
| Storm Lens | `Engine/Surface/StormLens.cs` | Grid chunker, `LensSession` with step, set, range extend and collapse, privacy blank. Range is implemented (it was cheap) and advertised as `selection.range: true`. |
| Surface endpoint | `Engine/Surface/SurfaceProtocol.cs` | Handshake with major-version check, capabilities, lens and selection views, copy, insert, transform, pass-through for other intents via `ISurfaceHost`. Lens and transform bodies are `sensitive`. |
| Transport spike | `Engine/Surface/SurfacePipe.cs` | Named pipe, current-user-only, line JSON, 64 KB cap, bad lines answered with `bad_request`, trace has no bodies. Works on Linux (unix socket) and Windows. |
| History | `ProtectedTranscriptStore : ITranscriptHistoryStore` | Settable `RetentionCount` (floor 3), `ClearAsync`, audio never retained. `RecentTranscripts.RecoveryListAsync` uses the retention count; the three-take window for surfaces is unchanged. |
| Insertion transaction | `IInsertionTransactionLog`, coordinator `TransactionLog` | Every insertion, including refused and held, is logged in memory with recovery text. `PreviousClipboardText` stays null because the clipboard service, not the coordinator, knows it. |
| VAD | `Engine/Audio/Vad.cs` (`EnergyVad`, `VadSpans`, `VadStage`), `Speech/SileroVad.cs` | Energy VAD works with no model. Silero runs against a local `silero_vad.onnx` (tested here with the model; synthetic audio only). |
| Parakeet | `Speech/ParakeetProvider.cs` | Compiles; reports unavailable until model files exist. **Never run against a real model.** |

## Implemented vs unavailable (companion capabilities)

- Implemented and tested: everything in the table except the two rows below.
- Unavailable by design: `lens.focus` (Fable phase), `pack.set` (no user pack level exists), `record.hold` (needs the Windows thread's hold handling), Gemini adapter (interface only).
- Unproven: Parakeet transcription quality and speed, Silero accuracy on real speech.

## Owner-only checks (not possible here)

1. Download a Parakeet TDT v3 int8 export (encoder, decoder, joiner, tokens) to a local folder and the Silero v5 `silero_vad.onnx`; run the one bounded comparison against offline Whisper (warm-start and final latency, project-name accuracy, CPU and memory, short vs long, vocabulary behavior).
2. Run the pipe on Windows with the Logi Cool J host; confirm reconnect and `CurrentUserOnly` behavior with the real client. Open hardware evidence is listed in `docs/contracts/logi-surface-v1.md` and `/channel_private/logi-integration.md`.
3. Run the registry importer on the local stacks-attacks clone (needs a tiny CLI or a settings button; not built) so `projects.dat` is filled.

## Wiring left for the app layer (other thread or next step)

- Register `ProjectRecognizer`, `RulePromptBuilder`, `ResearchRouter`, `SurfacePipeServer` and an `ISurfaceHost` in the app composition; call `VocabularyHintMerger` where settings hints are built.
- A Prompt Builder mode that calls `IPromptBuilder` (the current `PromptBuilder` mode still uses the model rewrite path).
- A settings control for `RetentionCount` and a provider choice for Parakeet.

## Stopping point

Stops before the Gemini adapter. The interfaces a Gemini research pass should be run against: `IResearchSource`, `IPromptBuilder`, `ISelectedChunkEditor`, `ITranscriptionProvider`, `ICredentialProvider`, `IUsageReporter`, `ProviderCapabilities`, and the rules in `2026-12-05-gemini-research-pass.md`. No Fable work was started.
