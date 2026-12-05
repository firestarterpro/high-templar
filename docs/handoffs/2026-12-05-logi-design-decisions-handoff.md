# Handoff: Logi Cool J console design decisions

Date: 2026-12-05
Scope: design only. Docs landed: `docs/contracts/logi-surface-v1.md` (contract) and `docs/handoffs/2026-12-05-logi-console-integration-spec.md` (pages, limits, build split). Logi Cool J side: `docs/briefs/2026-12-05-high-templar-extension-brief.md` in firestarterpro/logi-cool-j. No production code was written; merging these does not start implementation.

## Decisions and why

1. **Multi-page companion, no page cap** (owner). Five v1 pages: Modes, Takes, Storm Lens, Selected Text, Session. Why: the console should be a physical extension of High Templar, not nine shortcuts.
2. **Protocol is views + intents, never pages** (proposed, approved). Why: new pages become client manifests, so the IPC contract does not change per page; new data is an additive minor version.
3. **Dial rotation applies modes immediately; one-shot modes continue past the six core modes behind a soft stop** (owner). Why: tactile mode change; the soft stop prevents a fast spin arming a fun mode (dial bursts up to ±11 ticks per callback).
4. **Big-dial press is optional; a Dialpad button is the required fallback** (owner). Why: the press is unverified and nothing in v1 may depend on unproven hardware.
5. **`prefix.lock` and `clipboard.allowOnce` removed from v1** (owner). Why: both were deferred earlier; clipboard policy stays in the insertion subsystem and the console only displays it.
6. **`pack.set` is conditional** (owner). The current Engine has per-mode pack budgets and no user-selectable level, so it is capability-gated and absent until the functional build exposes one.
7. **Storm Lens** names the transcript navigator (owner): Grid Lens required, Focus Lens reserved for Fable unless free, Range Lens optional and capability-gated with fallback to single selection. Why: range selection is a strong interaction, but must not delay the functional build.
8. **Chunking algorithm is an Engine detail** (owner). The contract guarantees determinism, ordering, stable ids and ranges per text version, bounded text and continuation metadata. Why: chunking can improve without a protocol bump.
9. **Non-destructive v1** (owner). Replacement needs a revision model; v2 only, confirmed in Command Center.
10. **Transcript text may cross the local pipe, marked sensitive, never logged** (owner). Drawn into bitmaps on the Logi side; display names stay generic.
11. **Host: Logi Cool J v2 SDK plugin** (proposed, approved with draft v2). Why: dial callbacks, BitmapBuilder rendering and dynamic folders are already proven there; v3 direct adapters are not.

## Open hardware evidence (Phase 6)
Big-dial press; dynamic-folder persistence across foreground-app changes (highest risk); Dialpad buttons and roller inside a dynamic folder; keypad page buttons inside a folder; whether the Logi service logs display names; readable characters per tile. Each live test needs one bounded test notice and the owner's yes.

## Next
Build the WinUI 3 functional system (Phases 4 and 5). Phase 6 opens with the transport spike, then the hardware checks above, before any Logi adapter code.
