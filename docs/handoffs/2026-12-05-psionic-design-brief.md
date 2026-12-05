# Psionic design brief and owner decisions (locked 2026-12-05)

Owner decisions, relayed by the coordinator. Companion to `2026-12-05-gemini-ui-build-guide.md`; where they differ, this file and the owner's build handoff win.

## Decisions
1. **Balance.** Invisible by default, a deep cockpit on demand. Daily use is the HUD, global controls and Logi Cool J. The Command Center is deliberately rich when opened.
2. **Why.** Pride of ownership, focus and mood while working, one coherent family across the owner's apps. Not a generic Windows utility or AI dashboard.
3. **Psionic intensity 3/5.** Crystalline geometry, violet/cyan energy, controlled glow, meaningful motion, restrained for daily use. Strong effects mean an active state, never decoration.
4. **Private-first (updated 2026-12-05, owner).** High Templar becomes the PRIVATE personal edition; stop designing around public-repo asset limits. The owner's Science Facility, spacecraft and Protoss assets may be used deliberately (mode icons, backgrounds, HUD imagery, Logi key faces, accents, state sounds) where they help; readability, operational state and usability win. A sanitized public repo may come later from a clean export with original replacement assets and a privacy, license and secret review (deleting assets later does not make history safe). **Safety gate:** no licensed or game asset is committed until `gh repo view --json visibility` shows BOTH high-templar and logi-cool-j PRIVATE. Until then assets stay local, loaded from `%LOCALAPPDATA%\HighTemplar2\Assets\` (gitignored `Assets.local/` in the repo) with an original-geometry fallback. Still never in Git: keys, secrets, transcripts, audio, protected runtime state, private diagnostics. Status 2026-12-05: both repos are still PUBLIC.
5. **Surface priority.** (1) Logi Cool J keys, (2) Storm HUD, (3) Command Center, (4) Invocation Palette, (5) Recovery, (6) Settings, (7) Diagnostics.
6. **One design system.** Native WinUI and the Logi key faces share one token set. No WinUI-only restyle first.

Principle: an instrument, not an application. Speaking, seeing state, handling recent chunks on the 3x3 console, recovering a take and opening the cockpit are different scales of the same system.

## Tokens (shared by WinUI `Themes/PsionicTokens.xaml` and Logi `FaceRenderer`)
| Role | Hex | Use |
|---|---|---|
| Void | #0A0D14 | window and key background |
| Panel | #121726 | cards |
| Elevated | #1A2038 | raised, hover, selected |
| Hairline | #2A3358 | 1 px edges |
| Text / Dim / Muted | #F1F5F9 / #94A3B8 / #64748B | text |
| **Violet** (identity) | #8B7CFF | focus, selection, brand, active mode |
| Violet deep | #5B4DD6 | fills behind violet text |
| **Cyan** (listening) | #38BDF8 | Arming, Listening, Segmenting |
| **Amber** (processing) | #F59E0B | Transcribing, Transforming, Inserting |
| **Emerald** (confirmed) | #10B981 | Confirmed, Done |
| **Crimson** (attention) | #EF4444 | Failed, refused, protected refusal, cap reached |

State is never colour alone: each state also has its own orb geometry, label text and, on keys, a badge word.

## Motion
- Meaningful only: listening breathes (slow scale), processing turns an arc, done flashes once, failure holds still.
- Reduced motion (Windows animations off) replaces all of it with static geometry.
- Nothing animates while idle.

## Privacy and boundaries
Protected takes show masked metadata only on every surface. No partial transcript text is faked (`transcript.partial = false`). Engine, provider, insertion, clipboard, rate-limit, Dark Swarm and IPC schema are untouched.
