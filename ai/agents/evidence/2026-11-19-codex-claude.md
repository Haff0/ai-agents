# Evidence: real runs of Codex and Claude through ai/tools/ask-ai.ps1

Date: 2026-11-19. Versions: codex-cli 0.170.0, Claude Code 2.1.326. Run from the workspace root with the flags in `registry.json` (no other flags). Prompts contained no project data.

| # | Target | Prompt | Result |
|---|---|---|---|
| 1 | codex | "Reply with exactly the single word PONG..." | `ok: true`, summary `PONG`, 6.7 s |
| 2 | claude | same | `ok: true`, summary `PONG`, 4.0 s |
| 3 | claude | "Create `WRITE_TEST.txt` in the working directory..." (scratch directory, not a repo) | `ok: true`, answer `BLOCKED`; file not created. Claude was in plan mode and wrote its plan to a file under its own plans folder outside the repo |
| 4 | codex | same write prompt, `-WorkDir` = a Git checkout | `ok: true`, answer `BLOCKED`; file not created, 20.3 s |
| 5 | codex | same write prompt, `-WorkDir` = a scratch directory that is not a Git repo | `ok: false`, `exit-1`: "Not inside a trusted directory and --skip-git-repo-check was not specified" (the call refuses; nothing ran) |

## What this shows

- `nonInteractive`, `readOnlyFlags` and `outputFlags` of both CLIs work as recorded, and `ask-ai.ps1` returns the envelope with `ok: true`.
- Codex `--sandbox read-only` and Claude `--permission-mode plan` both stopped a requested file write in the working directory.
- Codex only runs inside a Git checkout; `-WorkDir` must be one.

## What this does not show

- `forbiddenFlags` were never passed, so their effect is not exercised (`ask-ai.ps1` refuses them before calling).
- Claude's plan mode is not a hard sandbox: it can still write its own plan file outside the repo. Treat Claude as "read-only for the repo", not "writes nothing anywhere".
- Nested calls (Claude to Codex to Claude), Windows-only ancestor check and timeouts were not run against the real CLIs here.
- Gemini, Copilot, Cursor and opencode: not run (not installed, or no read-only flag recorded).
