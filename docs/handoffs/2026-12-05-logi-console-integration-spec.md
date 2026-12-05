# High Templar x Logi Cool J: console companion spec (v3, approved)

Date: 2026-12-05
Status: **Approved in direction by the owner, docs only, not built.** The contract is `docs/contracts/logi-surface-v1.md` and wins where the two differ. Merging these docs does not start production implementation. Phase 6 still begins with the transport spike from directive section 11.

Evidence labels: **[verified]** spec sheet, SDK doc, repo report or code; **[repo report]** Logi Cool J's own owner-tested capability report; **[unverified]** needs a hardware check; **[estimate]** a guess.

## 0. Principles

1. High Templar is authoritative for transcript content, chunk boundaries, selection, modes, transformations, insertion, clipboard policy and diagnostics.
2. Logi Cool J presents what High Templar publishes and sends intent back. It never parses, rewrites or stores transcript text.
3. The protocol is views and intents, never pages. Pages are Logi Cool J manifests.
4. Nothing destructive happens from a key press in v1.
5. Short transcript text may cross the local pipe for display. It never reaches a log, repo, telemetry or hardware capture without explicit authorization for that test.
6. **No v1 workflow may depend only on the big-dial press** (L2). Every dial-press action also has an assigned Dialpad button.

## 1. Technical limitations

| # | Limitation | Evidence | Design response |
|---|---|---|---|
| L1 | The Dialpad has no display (battery and Easy-Switch LEDs only). | [verified] Logitech spec sheet | Status goes to the Storm HUD, a status tile and a keypad toast (section 4). |
| L2 | Big-dial press is **unverified**. The spec lists a dial, a roller and 4 buttons; Logi Cool J's report dropped "large-dial center click". | [unverified] | Dial press is an optional primary interaction if verified. A Dialpad button is the required fallback (section 2). |
| L3 | A plugin dynamic folder closes on Back, Home, page or workspace change and on a **foreground-application change**. | [verified] SDK dynamic-folder doc; Logi Cool J report | Biggest risk. First Phase 6 hardware test: do the pages persist when the dictation target takes focus, with the pages in the global profile? Fallbacks: an opener key on every app profile, or the v3 direct adapter. |
| L4 | Key canvas 116x116 px (panel 480x480 RGB). About 30 to 36 characters per tile, ~300 per page. | [verified] canvas sizes; char count [estimate] | Text paginates rather than shrinking. A one-minute take is about 3 Grid Lens pages. |
| L5 | Dial delivers bursts (`diff` -7 to +11 per callback). | [repo report] | The adapter quantizes ticks into steps; the server adds a soft stop between core and one-shot modes. |
| L6 | Command display names may be logged or cached by the Logi plugin service. | [unverified] | Transcript text is drawn into bitmaps only; display names stay generic. |
| L7 | Physical keypad page buttons belong to Options+; dynamic-folder delivery unknown. | [unverified] | Navigation never depends on them. |
| L8 | Command Center highlight needs Phase 5. | [verified] director handoff | `selection.highlight` returns `unavailable` until then. |
| L9 | `Transcript` is immutable and raw is never overwritten, but there is no revision history. | [verified] `Engine/Models/Transcript.cs` | Ranges anchor to an exact text version. Replacement waits for a revision model (v2). |
| L10 | No console haptics (SDK documents MX Master 4 only). | [repo report] | Feedback is visual only. |

## 2. Physical controls

| Control | Role |
|---|---|
| Keypad 3x3 | Page tiles. Dynamic folder with `Navigation = None`, so all 9 keys are ours. |
| Dial rotation | Navigates context: modes (Modes), takes (Takes), selection (Storm Lens), section transform mode (Selected Text). |
| **Dial press** | **Optional primary** if L2 verifies. Never the only route. |
| Dialpad button A | **Required fallback for dial press** on every page (Record on Modes, open take on Takes, open selection on Storm Lens). |
| Dialpad button B | Home (Modes). |
| Dialpad button C | Extend toggle for Range Lens (only when `selection.range` is offered), otherwise open the current context in High Templar. |
| Dialpad button D | Next page in the cycle. |
| Roller | Grid Lens page back and forward. |

Exact button assignment lives in Logi Cool J's private mapping. Record is also always reachable from the Record tile on Modes.

## 3. Pages (v1)

### Page 1: Modes
```
Raw     | Clean   | Codex
Copilot | Tight   | Handoff
Record  | Takes   | Insert
```
- The active mode is inverted (full colour field); others are dim outlines. An armed one-shot shows as a badge: `CLEAN → GROCERY ×1`.
- Dial rotation applies modes immediately: Raw, Clean, Codex, Copilot, Tight, Handoff, soft stop, then one-shot modes Strict Record, Clip-to-Text, Grocery, Fast Text, Banter (armed for one take, then back to the core mode). Clamps at both ends.
- Dial press (if verified) or button A: `record.toggle`. Record tile shows the live state and also toggles.
- Takes opens Page 2. Insert inserts the active take. Hold-to-talk is not in v1.

### Page 2: Takes
```
Take 1       | Take 2 | Take 3
Retransform  | Copy   | Insert
High Templar | Logs   | Back
```
- Take tiles: compact local preview (≤ 24 characters) plus age, mode glyph, target label and an insertion result dot. Previews are on by default; **privacy blank** on Session hides them.
- Pressing a take selects it; Retransform, Copy and Insert act on the selected take. Dial rotation moves the selection.
- Dial press (if verified) or button A: open the selected take in Storm Lens.

### Page 3: ⚡ Storm Lens
The 3x3 keys become a physical window into the active transcript (best text: transformed, else raw).
- **Grid Lens (required):** nine consecutive semantic chunks in reading order. Corner cues `‹` on tile 1 and `›` on tile 9 when pages exist before or after, and a thin progress bar along tiles 7 to 9. All nine tiles are text (approved in draft v2 over giving up tiles to Prev and Next).
- **Press a tile:** select it (`selection.set`). **Press the selected tile again:** open Page 4.
- **Dial rotation:** moves the selection (or the active endpoint of a range), turning the page past tile 9 or tile 1. **Roller:** page back and forward.
- **Dial press (if verified) or button A:** open or expand the selection in High Templar (`selection.open`). Never edits.
- **Range Lens (optional, capability `selection.range`):** press button C (Extend), then press another tile, and the passage between them illuminates as one range. While Extend is on, the dial moves the active endpoint. Press Extend again or tap a single tile to collapse. Without the capability the Extend control is hidden and everything works on single chunks.
- **Focus Lens (reserved for Fable):** the active chunk is centred with earlier context before it and later context after it, and the dial glides through. It uses the same `lens` view with `layout: focus`; it ships early only if it is essentially free.
- Live takes show raw text while processing and swap to the transformed text when it lands; selection maps to the nearest chunk.
- Keypad and Command Center stay in sync both ways through `selection.changed`.

### Page 4: Selected Text
```
Copy      | Insert    | Retransform
Previous  | Selected  | Next
Highlight | Open/Edit | Back
```
- Selected shows the chunk or range larger, with its position (`4/23` or `4–7/23`).
- Copy, Insert and Retransform act on the whole selection or range. Retransform makes a **derived preview** (copyable and insertable, shown in Command Center beside the original); it never replaces text.
- Dial rotation picks the mode used by Retransform (shown on the Retransform tile). Previous and Next move the selection.
- Highlight selects the range inside High Templar only, never in third-party apps. Open/Edit opens Command Center at the range; editing happens there.
- v2 only, after a revision model: proposed replacement with confirmation in Command Center.

### Page 5: Session / Status
```
Target    | Mode         | Recording
Provider  | Pack         | Usage
Clipboard | Insert State | Diagnostics
```
- Glanceable. Usage shows `CAP 78%` (the tighter of daily token and audio caps), amber at 70%, red at 90%, following the adjustable caps.
- **Clipboard is display-only.** Clipboard policy is owned by High Templar's insertion subsystem; the console never creates a second policy mechanism.
- **Pack** displays the context pack level or budget. It cycles only if the functional build exposes a user-selectable level (`pack.set` capability); otherwise it is display-only.
- Pressing other tiles opens the matching Command Center section; Diagnostics opens logs. Privacy blank toggle lives here (it is a High Templar setting the console can flip, not a surface-side filter).

### Future pages
Transcript editing, transform presets, app profiles, coding controls, prompt-building, history search, learned vocabulary, provider switching, clipboard tools, session diagnostics. Each is a new manifest; new data means an additive minor contract version. None are built speculatively.

## 4. Status feedback without a dial display (L1)
1. Storm HUD: the main status display, passive, never takes focus.
2. Status tiles: Record (Modes) and Recording (Session) always show `MODE · T#` and the state.
3. Toast: a 1.5 s overlay on the centre tile on any page (`LISTENING`, `TRANSFORMING`, `INSERTED`, `CAP 78%`, `INSERT FAILED`). Failures stay until the next press. Sent by High Templar as a `toast` event.

## 5. Chunker (Engine implementation detail, not contract)
The contract only guarantees deterministic ordered chunks, stable ids and ranges per exact text version, bounded display text and continuation metadata (contract section 5.1). The starting implementation idea, free to change without a protocol bump: score candidate breaks (sentence end highest, then clause punctuation, commas, clause words, plain gaps), choose breaks with a small dynamic program that fills tiles without overflowing, protect literals found by the existing `Safety` extractor, and keep it pure and tested.

## 6. Who builds what

| Piece | Repo | Phase |
|---|---|---|
| Chunker, text versions, selection service (single, then range), Grid Lens, derived previews | high-templar Engine | 6 |
| Pipe server, views, intents, sensitive-log guard | high-templar Application/Windows | 6 |
| Command Center highlight and selection sync | high-templar WinUI | 5 |
| Pipe client, reconnect, page manifests, tile renderer, toast, dial quantizer | logi-cool-j (v2 plugin host) | 6 |
| Owner mappings, button assignments, hardware evidence | logi-cool-j-private | 6 |
| Revision model and replacement | high-templar Engine | v2 |
| Focus Lens layout and all visuals | Fable phase | after acceptance |

## 7. Hardware evidence still needed (Phase 6, each with one bounded test notice and owner approval)
1. **Big-dial press:** does a press register at all, and through which SDK callback?
2. **Dynamic-folder persistence:** do the pages stay open when the dictation target app takes focus, in the global profile and with app-specific profiles present?
3. Whether Dialpad buttons and the roller reach a dynamic folder as encoder or button events.
4. Whether the keypad's physical page buttons reach a dynamic folder.
5. Whether the Logi plugin service logs command display names or images.
6. Readable characters per tile at the minimum comfortable font size (confirms `maxCharsPerTile`).
