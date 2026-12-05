# High Templar 2.0: mode redesign spec (Output Mode + Context Pack + Term Resolver)

Date: 2026-12-05
Status: **Proposed, not built.** Merges the owner's Gemini-assisted redesign with the Phase 3 rules-versus-LLM analysis and the Groq usage evidence. Open owner decisions are listed at the end. This repo is public: the spec is generic on purpose. The owner's glossary, project names, paths, people and standing rules live only in a local protected file, never here.

## Evidence this builds on

- Model in use: `openai/gpt-oss-20b` for rewrites (`GroqDefaults.TextModel`), `whisper-large-v3-turbo` for transcription.
- Groq free-plan limits (owner console snapshot, 2026-12-04): gpt-oss-20b 30 RPM, 1K RPD, **8K TPM, 200K TPD**; gpt-oss-120b has the same numbers as a separate bucket; whisper 20 RPM, 2K RPD, 7.2K audio s/hr, 28.8K audio s/day.
- 7-day logs: 123 rewrite calls at about 160 input and 60 output tokens each (about 220 per call); the busiest day used about 14 minutes of audio. Usage is far below every cap.
- Consequence for context injection: the token cap, not the request cap, is what a bigger prompt spends. At about 220 tokens per call the daily cap allows roughly 900 takes. A 300-token pack gives about 380 takes per day; an 800-token pack gives about 195. So the pack must be **selective**, not the whole glossary.

## Architecture: Output Mode + Context Pack

- **Two independent layers, each chosen on its own.** The Output Mode never decides which context is sent, and the Context Pack level never decides the text shape.
- **Output Mode** is the shape of the text. Chosen per take: per-app preference (existing `AppMode` learning), Logi Cool J or palette override, optional spoken prefix.
- **Context Pack level** is Off, Light (about 300 tokens) or Full (about 800 tokens). Each mode supplies a default level (the budget column below), and the user can override it per app, per take, or from a Logi Cool J button. The **Context Pack** is a small manifest assembled by code before the rewrite call, then a layer **Term Resolver** that runs across any mode.
- Order per take (unchanged from Phase 3): transcribe, store raw, build pack, rewrite or rules, validate, insert. A failed rewrite or failed validation never loses the raw text.

## Final lineup (8 visible modes)

Numeric values of existing modes (0 to 7) are never renumbered, because the prototype migration reads them. New modes append at 8 and up; retired ones stay in the enum as hidden aliases.

| Mode | Value | Replaces | Path | Rules-only share (estimate) | Pack budget |
|---|---|---|---|---|---|
| Raw | 0 | keep | no call | 100% | none |
| Clean (default) | 1 | keep | rules first, model only if uncertain | 65% | glossary hits only, about 150 tokens |
| Codex / CLI Agent | 8 | Coding (5), Prompt Builder (7) | model plus validator | 25% | up to 800 tokens |
| Copilot / Chat | 9 | new | model | 20% | up to 300, only facts triggered by the speech |
| Handoff / Spec | 10 | new | model plus code-made date and headings | 25% | up to 800 |
| Token-Tight | 13 | LLM Low-Usage (6), Shorthand (2) | rules pre-strip, then model plus validator | 35% | up to 300 |
| Strict Record | 11 | new | **rules only, never the model** | 90% | none; exact glossary matches only |
| Quick Comms | 12 | Formal (4) | model | 20% | up to 300 |

Hidden legacy: Plain English (3) stays selectable under an "other" list for anyone who uses it; Shorthand, Formal, Prompt Builder, Coding, LLM Low-Usage map to their replacements on migration and in saved per-app preferences. The estimates are guesses, not measurements.

Mode intent (generic):
- **Codex / CLI Agent:** turn a spoken dev task into an execution-ready prompt: resolve vague project mentions through the glossary, lock exact paths and flags, append the user's standing constraints, state acceptance criteria. Target-specific wording comes from the mode, not from the app name.
- **Copilot / Chat:** conversational, high-signal prompt; inject stack and setup facts only when the speech triggers them.
- **Handoff / Spec:** a spoken brain-dump becomes dated sections (Current facts, Decisions, Proposed changes, Open questions). The date and headings are produced by code, not the model.
- **Token-Tight:** maximum compression with every requirement, path, number and negative constraint kept.
- **Strict Record:** removes speech disfluencies only. No paraphrase, no smoothing; IDs, numbers, dates, times and rule references are copied exactly. Deterministic by design, so there is nothing to hallucinate.
- **Quick Comms:** direct email or message wording, no corporate filler.

## Context Pack

Built by an `IContextPackBuilder` in Engine (pure, testable) from:

1. **Target hint** (v1, free): process name and capability class from `ITargetService`. The window title is added in Phase 4 and is sent to the cloud only for apps the owner allows; long titles are truncated.
2. **Glossary hits** (v1): entries whose alias or fuzzy match appears in the raw text, ranked by score, within the mode's token budget (tokens estimated as characters divided by 4; lowest scores dropped first).
3. **Standing rules** (v1): per-mode lines the owner keeps (for example shell or deletion rules), included only for modes that need them.
4. **Clipboard** (opt-in, off by default): a size-capped excerpt, sent to the provider only on that take. Never written to diagnostics or logs. Needs an explicit per-use or per-app opt-in because it leaves the machine.
5. **Live git or folder scan:** deferred. It needs a Windows service and has the highest setup cost.

Glossary file: a user-owned JSON under `%LOCALAPPDATA%\HighTemplar2\`, protected like the other state (DPAPI). Entry: `kind` (repo, path, tool, person, term), `canonical`, `aliases[]`, optional `path`, `modes[]` or `apps[]` scope, optional `note`. It is never committed.

## Term Resolver (layer, not a mode)

- Exact alias match: replace with the canonical form deterministically (this is not a guess).
- Fuzzy or phonetic match (edit distance and sound-alike on aliases): score 0 to 1.
- Forgotten-reference phrases ("whatever I called it", "that tool") add the top candidates to the pack so the model can choose.
- Confidence policy (default): 0.9 and up inserts canonical silently only for exact matches; 0.6 to 0.9 inserts the best match followed by a visible `[?]`; below 0.6 inserts `[MISSING: <spoken description>]`. Strict Record never guesses: exact matches or the placeholder only. Nothing is ever silently guessed into a path or command.

## Safety validator (new, deterministic)

For Codex, Handoff and Token-Tight: extract literals from the raw text (paths, URLs, flags, numbers, quoted strings, version strings). If any is missing from the output, the rewrite counts as failed with `TransformFailed`, and the existing fallback applies (raw kept, insertion follows the user's `InsertPreference`). This catches the main risk of aggressive compression.

## Rules-first pre-pass (still pending owner approval)

Filler removal, spoken punctuation commands, learned replacement pairs and tiny-take skip run before any model call. Clean skips the model when rules are confident. The pre-pass is what keeps token cost down once packs are added.

## Build plan

1. Engine (pure, tested): extend `DictationMode` (append only), `ModeCatalog` (per-mode path, budget, validator flag), glossary model and matcher, `ContextPackBuilder`, literal validator, rules pre-pass. `ITransformProvider.TransformAsync` gains a context parameter.
2. Persistence: protected glossary file, migration of saved per-app mode preferences and `Last` mode to the new values.
3. Phase 4: window title in `TargetInfo`; allowlist for sending titles.
4. Phase 5: Command Center glossary editor and mode picker. Phase 6: Logi Cool J `mode.list` returns the new lineup.
5. Phase 7: measure token use per mode against the 200K daily cap; try gpt-oss-120b (separate bucket) for the heaviest modes.

## Settled from earlier evidence, so not asked again

- Model and limits: gpt-oss-20b, numbers above.
- Runtime context signals: window and process now (already captured), glossary now, clipboard opt-in, git scan deferred.
- Mode selection: per-app auto preference (existing learning), Logi or palette override, spoken prefix as a later optional layer.
- Forgotten-reference policy: visible marker by default, placeholder when unsure, never silent.

## Open owner decisions

See the Phase thread for the numbered questions; answers get appended here.

## Glossary seed source (verified 2026-12-05)

`firestarterpro/stacks-attacks` already holds 51 structured project records under `index/sources/*.md`, each with `name`, `aliases`, `kind`, `purpose` and `local_path`. The starter glossary is generated by a small script reading those fields into the local glossary file; the owner then edits it. The generated file is local-only (it contains local paths) and is never committed to this public repo. `STACKS.md` (about 30 KB) is a human catalog and is not parsed.

## Revision 2: two-tier plan (owner, 2026-12-04 evening)

The owner's later plan splits the lineup into two tiers. It supersedes the lineup table above where they differ; the architecture, context pack, safety validator and glossary sections still apply.

**Tier 1: six core modes on Logi Cool J buttons or the dial** (slot, mode, default pack): 1 Raw (none); 2 Clean, default (small proper-noun list); 3 Codex / Agent (glossary plus clipboard); 4 Copilot / Chat (glossary plus a compact stack card); 5 Tight, replacing LLM Low-Usage and Shorthand (names only); 6 Handoff, replacing Prompt Builder (glossary plus clipboard).

**Tier 2: spoken-prefix modes** (a prefix at the start of the speech selects the mode and is stripped, no console needed): Clip-to-Text (prefix "Text clip"), Grocery List ("Grocery"), Fast Text ("Quick text"), Banter ("Hype" or "Roast"). Fast Text absorbs the earlier Quick Comms idea. Proposed addition pending the owner: Strict Record as a rules-only prefix mode.

Enum additions (append only): ClipToText 14, GroceryList 15, FastText 16, Banter 17. Retired ids stay as hidden aliases: Shorthand and LLM Low-Usage map to Tight, Prompt Builder and Coding to Codex / Agent, Formal to Clean.

Prefix routing (code, not the model): after transcription, match the first four words against the prefix table, case-insensitive with edit distance of at most 1, ignore trailing punctuation, strip the match. No match means the current console mode. Distinct two-syllable triggers are preferred. The prefix words are also passed to Whisper as a vocabulary hint to reduce mishearing.

Rules-only share (estimate): Grocery 45%, Fast Text 20%, Clip-to-Text 10%, Banter under 5%.

Decisions taken in this revision:
- **Silent best-guess name resolution is adopted** because the owner prefers it, with a code safeguard: any path or repo name in a rewrite must exist in the glossary or the speech, otherwise the rewrite fails validation and the raw text is kept. Fuzzy matches below the confidence floor still get `[MISSING: …]`.
- **Clipboard** is read only by modes that declare it, so choosing the mode is the consent; the HUD shows when it was used. A local guard masks strings that look like API keys, tokens or passwords before sending, and clipboard text is never written to diagnostics.
- **Clipboard size cap:** the daily and per-minute token caps (200K and 8K) mean a "huge" clipboard cannot be sent whole. Default cap 1,500 tokens with a visible truncation notice; the owner can change it.
- **Gemini multimodal single-pass audio (proposed in the owner's plan)** is not adopted yet. It would add a new provider, a new key and sending voice audio to Google, which conflicts with the standing "no paid or metered services" rule until verified, and a single call that returns only the final text would break the rule that the raw transcript is saved first. If adopted later it must return raw and final text separately (structured output) and sit behind the existing provider interfaces. Gemini limits, model id and cost are unverified.

## Owner decisions, 2026-12-05
- Fun-mode share is about 5%; no extra work needed.
- Copilot builds the glossary generator: see `2026-12-05-copilot-glossary-generator-brief.md`.
- Strict Record stays as a rules-only prefix mode.
- Offline Whisper fallback and the rules-first pre-pass are approved and built.
- Usage cap meter in the app with caps adjustable in settings (including the clipboard cap). Engine side is built (`UsageMeter`, `UsageCaps`, persisted `Caps`); the meter UI is Phase 5.
- Optional Gemini provider, option (b): returns raw and final text separately. Not built. Model id, limits, cost and privacy are unverified and it conflicts with the no-metered-services rule until the owner decides.
