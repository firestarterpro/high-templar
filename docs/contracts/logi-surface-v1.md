# High Templar Surface Contract v1 (Logi Cool J and other control surfaces)

Date: 2026-12-05
Status: **Implemented in High Templar 2.0 (2026-12-05); transport confirmed by the Phase 6 spike.** Originally approved as docs only. Phase 6 starts with the bounded transport spike required by the build directive (section 11). The spike may change the transport (section 2) but not the views, intents or guarantees below. Production implementation is not started by merging this file.
Companion spec: `docs/handoffs/2026-12-05-logi-console-integration-spec.md` (pages, hardware limits, build split). Where the two differ, this contract wins.

## 1. Roles

- **High Templar** (server) is authoritative for dictation state, modes, transcript content, chunk boundaries, selection, transformations, insertion, clipboard policy and diagnostics.
- **The surface** (client, first one is Logi Cool J) presents what High Templar publishes and sends user intent. It never parses, rewrites, chunks or stores transcript text.
- The protocol is **views** (published data) and **intents** (requests). It has no notion of pages. Surface pages are client-side manifests, so adding a page that uses existing views and intents requires no protocol change.

## 2. Transport (recommended; confirmed by the Phase 6 spike)

- Windows named pipe per user: `\\.\pipe\HighTemplar.Surface.v1.<user-sid-hash>`, created with `PipeOptions.CurrentUserOnly`. `<user-sid-hash>` is the first 16 lowercase hex characters of SHA-256 over the UTF-8 text of the current user's SID string (for example `S-1-5-21-...`); High Templar exposes it as `SurfacePipeServer.NameFor(sid)`. The server uses 64 KB pipe buffers. High Templar listens; surfaces connect.
- UTF-8 JSON, one message per line, 64 KB maximum per message.
- Client reconnect with backoff 0.5 s to 5 s plus jitter. `ping`/`pong` every 5 s; three misses mean disconnected. After reconnecting the client re-sends `hello`, re-subscribes and receives fresh snapshots.
- No shared mutable files and no simulated shortcuts as the integration path.

## 3. Envelope

```json
{"v":1,"kind":"req|res|evt","id":"c-42","name":"selection.set","corr":"optional-correlation","sensitive":false,"body":{}}
```

- `id` is unique per sender; a `res` echoes the request `id`.
- `sensitive: true` marks a body that contains transcript text. **Neither side may log, persist, trace or include a sensitive body in crash output.** Logs may record `kind`, `name`, `id`, `corr`, byte size and latency only.
- Error responses: `{"ok":false,"code":"…","message":"…"}`. `message` never contains transcript text. Codes: `unsupported`, `unavailable`, `stale_selection`, `not_found`, `busy`, `cap_reached`, `protected_target`, `version_mismatch`, `bad_request`, `internal`.

## 4. Handshake, versioning and capabilities

Client:
```json
{"kind":"req","name":"hello","body":{"client":"logi-cool-j","clientVersion":"x.y.z","contract":{"major":1,"minor":0},
 "surface":{"rows":3,"cols":3,"tilePx":116,"maxCharsPerTile":34,"maxLines":3}}}
```
Server:
```json
{"kind":"res","name":"hello","body":{"ok":true,"contract":{"major":1,"minor":0},"server":"high-templar","serverVersion":"x.y.z",
 "views":["service","session","modes","takes","lens","selection","usage"],
 "intents":["record.toggle","…"],
 "capabilities":{"lens.grid":true,"lens.focus":false,"selection.range":false,"pack.set":false,"record.hold":false,"transcript.partial":false},
 "limits":{"maxRecent":3,"previewChars":24}}}
```

- **Major** must match or both sides enter `version_mismatch` (the surface shows "High Templar needs update"; High Templar shows a notice). No other traffic is allowed.
- **Minor** changes are additive only: new views, intents, fields or capabilities. Receivers ignore unknown fields. An unknown intent returns `unsupported`.
- **Capabilities** gate optional behaviour. A surface must check them and hide or fall back, never assume. A capability that is `false` or absent means "not available"; the related intents return `unsupported`.
- **`transcript.partial` is `false` (functional freeze decision, 2026-12-05).** High Templar does not publish true partial (in-speech) transcription: no word, chunk or fragment of a take exists on the pipe while the owner is still speaking. A surface must not draw a "typing as you speak" state. This may be revisited after the freeze with local Parakeet and Silero partial transcription; that would be an additive minor change that flips this capability to `true` and says how partial text is published.

## 5. Storm Lens (transcript navigation primitive)

Storm Lens is the transcript window that a surface draws. It is defined for any `rows x cols`, not only 3x3.

| Lens | Meaning | v1 status |
|---|---|---|
| **Grid Lens** | consecutive semantic chunks in reading order, paged | **required** (`lens.grid`) |
| **Focus Lens** | moving window: the active chunk is conceptually centred, earlier context above and before it, later context after and below it | reserved for the Fable phase (`lens.focus`); may ship early only if it falls out of the same primitive at no cost |
| **Range Lens** | a contiguous multi-chunk selection shown as one illuminated passage | optional (`selection.range`); falls back to single-chunk selection without blocking release |

### 5.1 Chunk guarantees (the compatibility contract)

How High Templar finds semantic boundaries (scoring, weights, heuristics) is an **Engine implementation detail and not part of this contract**. It can change in any release without a protocol bump. The contract guarantees only:

1. **Determinism.** The same exact text version and the same surface metrics produce the same chunks, in the same order.
2. **Ordering.** Chunks are a gap-free, non-overlapping, ordered cover of the text (whitespace between chunks may be trimmed for display).
3. **Stable identity per text version.** `textRef = {transcriptId, field, version}` where `field` is `raw`, `transformed` or `derived:<id>` and `version` is an opaque token that changes whenever the text changes. `chunkId` is opaque and stable for that `textRef`. A chunker change on the server may produce new chunk ids for the same text, which surfaces handle like any `stale_selection`.
4. **Ranges.** Each chunk carries `start` and `length` (UTF-16 offsets into that exact text version) for display and diagnostics. Intents identify chunks by `chunkId` only; High Templar never trusts offsets sent by a surface.
5. **Bounded display text.** A chunk's `text` fits `maxCharsPerTile` from `hello` and contains no line breaks (runs of whitespace, newlines included, become one space); the surface wraps it within its own `maxLines`. The server never cuts a surrogate pair. A literal longer than a tile (path, URL) is never split mid-literal; it gets its own chunk with `display` truncated and `truncated: true`.
6. **Continuation metadata.** Each lens response reports `pageIndex`, `pageCount`, `chunkCount`, `hasPrevious`, `hasNext`, and per cell `continuesFromPrevious` / `continuesToNext` when a sentence crosses a cell boundary.

### 5.2 Lens view

`view.subscribe {"view":"lens","params":{"textRef":"active"|{…},"layout":"grid"|"focus","rows":3,"cols":3,"anchor":{"page":0}|{"chunkId":"…"}}}`

Body of `view.changed` for `lens` (sensitive):
```json
{"textRef":{"transcriptId":"…","field":"transformed","version":"v7f3a"},"layout":"grid","rows":3,"cols":3,
 "pageIndex":1,"pageCount":4,"chunkCount":31,"hasPrevious":true,"hasNext":true,"live":false,
 "cells":[{"r":0,"c":0,"chunkId":"…","index":9,"text":"so the dial moves","truncated":false,
           "role":"chunk|selected|rangeStart|rangeEnd|inRange|context|empty",
           "continuesFromPrevious":true,"continuesToNext":false}]}
```

- **When `live` is true (v1).** `live: true` means: *this exact take's raw text is durable and its rewrite is running now*. The host sets it only for the take the dictation engine is currently processing (identified by take id, not "the newest take"), only while that take is in the rewrite step. It is **false** for any older take (including the previous take while a new one is still being transcribed), for a take the owner pinned with `transcript.select`, and again as soon as the rewrite ends, whether it succeeded, failed or was cancelled. A change of `live` on the same text is published as a new `view.changed` lens event (the `textRef` is unchanged).
- **v1 has no in-speech text (capability `transcript.partial: false`).** Audio is cut into segments and each segment is transcribed once, whole, after it ends. While the owner is still speaking, and while a segment is being transcribed, there is no text for the new take: the lens keeps showing the previous take, unflagged (`live: false`), and `session.state` (`listening`, then `processing`) is the accurate recording and processing signal that something newer is coming. Transcript chunks are published only after a completed pause or segment: raw text appears at the moment the rewrite starts (`live: true`); the transformed text replaces it when the rewrite lands (new `version`, `live: false`). No view carries a partial, interim or streaming field. True partial transcription is not built in v1; it is an owner product decision, to be revisited after the freeze with local Parakeet and Silero (see section 4).
- **`protected` (lens body, boolean).** A take dictated at, or refused for, a protected field is marked on the transcript itself (sticky, set when the take is first saved). Its lens is **one masked cell on one page** from the first lens event, whatever the length of the words: `chunkCount: 1`, `pageCount: 1`, `hasNext`/`hasPrevious` false, one cell with `text: "•••"` (no truncation or continuation marks), every other cell `empty`, and `protected: true`. `textRef.version` and the chunk id are **not derived from the text**: they are tokens from the take id and a counter that moves only when the take's text changes (so a stale selection is still detected). The same holds while the take is still being rewritten. If the flag appears after text was already shown, the host republishes the lens (and `selection.changed`) in this masked shape. Section 9 lists everything a surface receives for a protected take.
- For `focus`, `anchor` is a `chunkId` and the server decides placement. The surface draws cells as given.

### 5.3 Selection

- One selection per surface connection, owned by High Templar. Baseline: a single chunk `{textRef, anchorChunkId}`.
- With `selection.range`: `{textRef, anchorChunkId, activeChunkId}`. The range is every chunk between the two inclusive, contiguous only. The **active endpoint** is the one the dial moves.
- Every change from any surface (keypad or Command Center) emits `selection.changed`, so all surfaces stay in sync.
- If an intent names a `version` that is no longer current, the response is `stale_selection` with the nearest equivalent selection in the current version; the surface re-renders.
- **Selection is non-destructive.** Copy, insert and transform act on the selection; nothing replaces transcript text in v1.

## 6. Views

Subscribe with `view.subscribe {view, params}`, unsubscribe with `view.unsubscribe {view}`. Updates arrive as `view.changed {view, body}` with a full snapshot.

| View | Body | Sensitive |
|---|---|---|
| `service` | availability, contract, server version | no |
| `session` | dictation state (`idle`, `arming`, `listening`, `processing`, `transformed`, `inserted`, `failed`), current mode, armed one-shot mode, active transcript id, `activeProtected`, target label (empty for a protected take) and capability class, transcription provider, context pack level or budget, clipboard policy state (display only), last insertion result, failure reason code | no |
| `modes` | ordered ring: id, label, glyph id, colour token, tier (`core` or `oneshot`), default pack | no |
| `takes` | up to 3: id, slot, captured, mode, transform result, insertion result, target label (empty for a protected take), `protected`, `preview` (at most `previewChars`; exactly `•••` for a protected take) | **yes** |
| `lens` | section 5.2 | **yes** |
| `selection` | textRef, anchorChunkId, activeChunkId, startIndex, endIndex, chunkCount | no |
| `usage` | daily token and audio percentage, warning thresholds (from the adjustable caps). **Per-minute limits are enforced by the host before each Groq call (owner decision, 2026-12-05)**: speech 20 requests/min, 2,000/day, 7,200 audio s/hour; text 30 requests/min, 8,000 tokens/min, all adjustable defaults. The view still carries only the daily meter; the capacity read-model (`UsageMeter.Capacity`) is read-only and not yet published on the pipe | no |

### 6.1 View snapshot shapes (implemented)

`view.subscribe` for any view answers with the current snapshot as the response body, and every later change arrives as `view.changed {view, body}` with the full new snapshot (only when the content changed). A view the host cannot fill yet answers `{"available": false}`.

- `service`: `{available, contract:{major,minor}, serverVersion}`
- Mode ids are **numbers** in `modes[].id` and `session.mode`. `mode.select {mode}` accepts that number, the same number as text, or the mode name (case-insensitive); an unknown mode answers `bad_request`.
- `session`: `{state: idle|arming|listening|processing|inserted|failed, mode (int id), modeLabel, armedMode (null in v1), activeTranscriptId, activeProtected, target (label; empty when the active take is protected), provider, clipboardPolicy, lastInsertion, failureReason (null or reason code name), privacyBlank}`
- `modes`: `{modes:[{id (int), label, tier: core|oneshot, slot, current}]}`
- `takes` (sensitive): `{takes:[{id, slot, captured, mode, transform, insertion, target, protected, preview}]}`; `preview` is at most 24 characters and empty when privacy blank is on; for a protected take it is the constant `•••` and `target` is empty.
- `lens` gained the boolean `protected` and `session` gained `activeProtected` (additive minor fields, 2026-12-05; receivers ignore unknown fields, so older surfaces keep working).
- `usage`: `{audioPercent, textTokenPercent, textRequestPercent, warn, atCap}`

## 7. Intents

Required by the build directive (names fixed):
`record.toggle`, `record.hold.start`, `record.hold.stop`, `mode.list`, `mode.select {mode}`, `transcript.recent.list` (at most 3), `transcript.select {id}`, `transcript.transform {id, mode}`, `transcript.copy {id}`, `transcript.insert {id}`, `app.open {view?, id?, chunkId?}`, `logs.open`.

Added in v1:

| Intent | Notes |
|---|---|
| `mode.step {delta}` | dial input; server applies ring order, clamping and the soft stop between core and one-shot tiers; any whole `delta` is accepted and clamps to the ends (arithmetic is wide, so a huge value never wraps to the other end) |
| `mode.arm {mode}` | one-shot mode for the next take only |
| `lens.page {delta}` | Grid Lens page back or forward |
| `selection.set {chunkId}` | single selection; resets any range |
| `selection.step {delta}` | moves the selection, or the active endpoint of a range; crosses pages |
| `selection.extend {chunkId}` | capability `selection.range`; sets the active endpoint |
| `selection.collapse` | capability `selection.range`; back to single chunk at the active endpoint |
| `selection.open {edit?}` | opens Command Center at the selection; `edit` opens the editor view (editing happens there) |
| `selection.highlight` | highlights the selection inside High Templar only; `unavailable` until Command Center supports it; never touches third-party apps |
| `selection.copy`, `selection.insert` | act on the selection or range; follow High Templar's insertion and clipboard policy. On a protected take `selection.insert` answers `protected_target`; `selection.copy` copies the whole take on this PC only and answers without text |
| `selection.transform {mode}` | `mode` is the mode name (for example `Tight`); the older field `instruction` is still accepted. Returns a new `derived` textRef (preview); never replaces the source. On a protected take it answers `protected_target` before anything is sent anywhere |
| `privacy.set {on}`, `privacy.toggle` | privacy blank on or off; answers `{privacyBlank}`; the lens re-renders without text |
| `pack.set {level}` | **conditional**: offered only when the functional build exposes a user-selectable pack level (capability `pack.set`) |

Not in v1 (deferred by owner decision): `prefix.lock`, `clipboard.allowOnce`. Clipboard behaviour is owned by High Templar's insertion and clipboard policy; surfaces only display it. Reserved for v2 (requires a transcript revision model): `selection.replace.propose`, `selection.replace.confirm` (confirmation in Command Center only).

### 7.1 What is implemented, and how a host answer maps to a response (2026-12-05)

- **`app.open` and `selection.open` only bring Command Center to the front in this build.** The optional `view`, `id` and `chunkId` fields are accepted and ignored: there is no deep link into a view, a take or a chunk yet. A surface must not promise more than "open High Templar".
- **Field types.** Intent fields are read tolerantly. A number may arrive as a JSON number or as numeric text. `selection.transform {mode}` accepts the mode name, or the mode's numeric id as a number or as text (resolved to the name); an unknown numeric id, or a field of an unusable type (for example `delta: "x"`, `contract.major: {}`), answers `bad_request`. A malformed request never answers `internal`.
- **Slow actions are acknowledged, not awaited.** `record.toggle` while a session is active starts the stop and answers at once with `{started:false, state}` (the background step only ever stops: if the session ended in the meantime nothing starts; a hold-to-talk session is not stopped by a toggle, it ends on release); transcription, rewrite and insertion then report through the `session` view and `view.changed` events. (`selection.insert`, `selection.transform` and `transcript.*` still answer when finished.)
- Implemented by High Templar: the surface intents listed in `hello.intents`, which include `transcript.select {id}` (the lens and `session.activeTranscriptId` follow the picked take until the next take finishes) and `transcript.transform {id, mode}` (re-runs the rewrite for that take; a failure keeps the previous text and answers `unavailable`).
- **Not implemented:** `record.hold.start`, `record.hold.stop` (capability `record.hold` is `false`; the intents answer `unsupported`), `mode.arm`, `pack.set` (capability `false`). `selection.highlight` answers `unavailable`, never a silent success.
- A host action that did not happen answers `{"ok":false,"code":...}`: `not_found` (unknown id), `bad_request` (missing or invalid field), `protected_target`, `unavailable`. `transcript.copy` and `transcript.insert` answer `ok:true` only when the outcome is `Confirmed`, `Unconfirmed` or `CopiedOnly`; `Held`, `Refused` and `Failed` answer `ok:false` with the outcome in the body.
- **Insertion safety.** A destination is never typed into when it is a protected field (`protected_target`), and also when High Templar could not establish that it is *not* one (a browser or Electron field that UI Automation did not answer for): that take is copied only, reason `TargetProtectionUnverified`.

## 8. Events

`view.changed`, `selection.changed`, `toast {text, severity: info|warn|error, ttlMs}` (short status text the surface may overlay; never transcript text), `insertion.result {outcome, reason}`, `failure {code}`, `service.stopping`. All are emitted by the implementation: toast and failure when a take ends in a notice or failure, `service.stopping` when the app quits. `hello.intents` lists both the surface intents and the host intents (`record.toggle`, `mode.list`, `mode.select`, `mode.step`, `transcript.recent.list`, `transcript.copy`, `transcript.insert`, `app.open`, `logs.open`).

## 10. Conformance fixtures

`docs/contracts/fixtures/view.<name>.json` are the snapshots the real host publishes, with synthetic text only (ids, versions and chunk ids normalised). High Templar's tests regenerate them (`HT_UPDATE_FIXTURES=1`) and fail when the host drifts from them; Logi Cool J keeps a copy under `v2/tests/LogiCoolJ.Surface.Tests/fixtures/high-templar` and its parser tests read it. A contract change updates the fixtures, the doc and both parsers in the same pair of commits.

## 9. Privacy rules (binding on both sides)

- Transcript text may cross the pipe only in `takes.preview` and `lens` cells, always with `sensitive: true`.
- It must not be written to: either side's logs, High Templar diagnostics, the Logi plugin service (draw text into bitmaps; keep command display names generic), telemetry, crash dumps, repository files, or hardware evidence captures unless the owner authorizes a specific test. Tests and fixtures use synthetic text.
- **Protected takes are sticky and masked.** A take dictated at, or refused for, a protected or password field carries a sticky protected mark from its first save, decided per take from where the owner is when the take is spoken (the destination is observed again before the first save, not only at session start, so a hands-free session that moves into a password field is covered; if that observation fails, the take is treated as protected). It holds even before an insertion result exists, when the destination window has closed, and under hold-for-review and copy-only. One shared rule, `Transcript.IsProtected` (which also recognises transcripts stored before the flag existed by their recorded refusal), is asked by every path: the surface adapter, `TranscriptUseCases` (retransform, insert again) and the Command Center.
- **What a protected take may never do (owner decision, 2026-12-05).** It is never automatically inserted elsewhere (`selection.insert` and `transcript.insert` answer `protected_target`, and so do the Command Center's re-insert actions), never sent for external rewriting (`selection.transform`, `transcript.transform` and any chunk-editor call answer `protected_target` and never reach the chunk editor or a provider; the recovery log keeps no text for it), never shown as text on Logi Cool J surfaces, and never routed to Dark Swarm or any external provider. The only action that stays is an explicit local copy (`selection.copy`, `transcript.copy`, Command Center Copy): it puts the words on this PC's clipboard and the response carries no text.
- **Exactly what Logi receives for a protected take (masked metadata only):** the take's state (`transform`, and the session `state`), its mode (`mode` id; the label comes from the `modes` view), its age (`captured`), its insertion status code (`insertion`, and `session.lastInsertion`), and `protected: true` (`takes[].protected`, `lens.protected`, `session.activeProtected`). Nothing else: `takes.preview` is the constant `•••`; the `target` label is empty; the lens is one masked cell on one page (`chunkCount` 1, `pageCount` 1, one `•••` cell, no truncation or continuation marks); `textRef.version`, `chunkId` and the selection ids come from the take id and a counter, never from the words; `selection` reports `chunkCount` 1. No length, chunk count, page count, cell fill, hash or fragment of the words is observable, and no response to a copy, insert or transform request carries text.
- Known limitations (v1): a degradable destination whose protection could not be verified (`TargetProtectionUnverified`) is copy-only and is not masked, because "not verified" is not "known protected". The masked lens still reveals that a take exists and that it is protected (that is the point of `protected: true`). Privacy blank keeps the ordinary chunk and page structure of an unprotected take and only blanks its text.
- A High Templar setting **privacy blank** sends metadata only (no text) to all surfaces, for screen sharing.
