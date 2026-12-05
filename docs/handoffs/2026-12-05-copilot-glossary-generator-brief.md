# Brief for Copilot: local glossary generator (2026-12-05)

Goal: a small local script that turns the owner's project registry into the glossary JSON that High Templar imports. Output stays on the owner's machine and is never committed.

## Input
`stacks-attacks/index/sources/*.md` in the owner's local clone. Read these front-matter fields per file: `name`, `aliases` (list, may be absent), `kind`, `purpose`, `local_path`.

## Output
One JSON array written to a local path outside any repo (for example `%LOCALAPPDATA%\HighTemplar\glossary-import.json`). Each element matches `GlossaryEntry` in `src/HighTemplar.Engine/Modes/Glossary.cs`:
- `kind`: one of Repo, Path, Tool, Person, Term (map registry `kind` to the closest)
- `canonical`: registry `name`
- `aliases`: registry aliases plus spoken variants (lowercase, spaces for hyphens, no punctuation)
- `path`: `local_path` when present
- `note`: `purpose`, trimmed to 80 characters

## Rules
- Never write the output into a git repository. Add nothing to `.gitignore` as a substitute.
- No secrets, tokens or personal data beyond names and paths already in the registry.
- Skip entries with no name. Report the count and any skipped files.
- Import with `ProtectedGlossaryStore.Import(json)`; the app then keeps it DPAPI-protected.

## Done when
Running the script on the local clone produces valid JSON that `Import` accepts and returns the expected count.
