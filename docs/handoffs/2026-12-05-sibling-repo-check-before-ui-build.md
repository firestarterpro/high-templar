# 2026-12-05 Sibling repo check before the native Psionic UI build

Owner asked to check Science Facility and Evolution Chamber before proceeding. Read-only review of `origin/main` of both repos plus Stacks Attacks. No code changed. Labels: **Evidence** = read in a repo file; **Inference** = my reading, not verified.

## Current route (unchanged by this check)
AGY declared FUNCTIONAL FREEZE READY (HT a1b25cc, PR 9 merged, feature head 713948c; Logi Cool J PR 14 at 17745a3 still draft). Next: Opus 5.5 Medium builds the native WinUI Psionic UI and Logi companion surfaces from a1b25cc -> Sonnet 5.5 Medium cleanup -> fresh AGY UI review -> Fable optional -> physical acceptance -> merge. No auto-merge to `main`.

## Science Facility (`firestarterpro/science-facility`, private)
- **Evidence:** Local-first reconstruction of archived game media (images, sprite frames, sounds, timing, provenance). Python, SQLite `sf_` staging tables over a Storage Index backup. Main at 63ec120 (PR 1, audio staging import, merged 2026-12-05). Branch `codex/science-facility-visual` has visual-import commits not yet in main. Visual and relationship work is "future work"; audio staging only.
- **Evidence:** Rules: never commit media or local paths; never touch the live Dell catalog; Storage Index stays authoritative for file identity.
- **Evidence:** No mention of High Templar, WinUI, Logi or Dark Swarm anywhere in its docs.
- **Implication (inference):** None for the UI build. No shared components, design tokens or routing. Only overlap is Storage Index as a shared catalog, which High Templar already treats as a context source it keeps no copies of.

## Evolution Chamber (`firestarterpro/evolution-chamber`, private)
- **Evidence:** Local-first offline vector/raster/sprite/icon studio (Vite + React + TypeScript frontend, Python FastAPI sidecar). Main at a248218; Wave 0 done, Wave 1 (document model, Draw workspace, "Theme Vault Lite" tokens) is the active profile. Gate 1 is offline-only; Gate 2 (Creative Bus, Budget Governor, NIM, Kimi, Google image) is optional and later.
- **Evidence:** Its own Claude Director profile: Opus lead, Sonnet for non-overlapping packages, different Claude model for first review, AGY read-only checkpoint audit, no merges or paid calls without owner approval. Same shape as the route above.
- **Evidence:** It will export Logi Cool J tiles (3x3 geometry, JPEG byte limits) but only "export contract only" and verified in its Wave 2, from the `logi-cool-j` repo's evidence.
- **Evidence:** It is a web stack; High Templar's UI is native WinUI 3. Nothing in it is a shared component library.
- **Implication (inference):** No design system or component to reuse in the WinUI build. Do not import its Theme Vault tokens. If Evolution Chamber later renders Logi tiles, High Templar's Logi surface contract (`2026-12-05-logi-console-integration-spec.md`) must stay the source for what High Templar sends; Evolution Chamber's tile geometry should be checked against it rather than the other way round.
- **Implication (inference):** It does not touch dictation, so it is outside the HT Start->Insert path and the Dark Swarm boundary below.

## Stacks Attacks and Dark Swarm (context, not requested)
- **Evidence:** stacks-attacks main 282c86e. Dark Swarm record updated (Gemini tier, $5/month governor, NIM verified live). Dark Swarm's CLAUDE.md: NIM is cloud processing, no PII or confidential data; paid inference Gemini only, capped.
- **Implication (inference):** Unchanged boundary. Dark Swarm stays off the Start/Speak/Transcribe/Transform/Insert path; protected takes never leave the machine.

## What this changes for the UI build
Nothing blocking. No new constraints, no design system to adopt, no cross-project dependency. Proceed with the existing route. Open items stay as recorded in the director handoff (Logi PR 14 draft, native UI build next).

## Not checked
Private repos' non-main branches beyond names; Claude projects with these names (no access from this thread); local Windows worktrees.
