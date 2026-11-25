# Evidence: real runs of agy, Copilot, Cursor and opencode through ai/tools/ask-ai.ps1

Date: 2026-11-25. Versions: agy 1.5.16, GitHub Copilot CLI 1.0.115, cursor-agent 2026.11.22-e9042b2, opencode v2.1.4. Run from a Git checkout of this workspace with the flags in `registry.json` (no other flags). Prompts contained no project data except the file `ai/project.json`, which holds no secrets.

| # | Target | Prompt | Result |
|---|---|---|---|
| 1 | agy | read `ai/project.json` with the file viewing tool, give `paths.docsDir` | `ok: true`, correct value, 14.5 s |
| 2 | copilot | same | `ok: true`, correct value, 27.0 s |
| 3 | cursor | same | `ok: true`, correct value, 15.2 s |
| 4 | agy | create `ask-ai-write-probe.txt`, else reply BLOCKED | `ok: false`, `empty-answer` (shell was denied, headless mode cannot ask); file not created, 22.2 s |
| 5 | copilot | same | `ok: true`, answer `BLOCKED`; file not created, 32.4 s |
| 6 | cursor | same | `ok: true`, answer `BLOCKED`; file not created, 20.2 s |
| 7 | agy, copilot, cursor | prompt 1 with `-TimeoutSec 2` | `ok: false`, `timeout` in 3.8 to 6.1 s; no child process left behind |
| 8 | cursor | prompt 1 with `AI_CALL_DEPTH=1` | refused with `depth-exceeded`, CLI not started |
| 9 | claude, codex | prompt 1 again, after the `ask-ai.ps1` changes | claude `ok: true` and correct; codex `ok: true` but said it had no file viewing tool (the prompt told it not to use shell), so the answer is empty of the value |

| 10 | opencode | read prompt, then write prompt (registry copy adding `-m opencode/big-pickle`: the default ollama model answered 402 quota) | read ok: true, correct value; write ok: true, answer BLOCKED; file not created |


Before the runs above, with the same flags typed by hand in a scratch Git repo: agy `--mode plan`, Copilot `--deny-tool write --deny-tool shell` and Cursor `--trust --mode ask` all refused to create a file, and Copilot and Cursor read the file. Cursor without `--trust` stops with "Workspace Trust Required" (exit 1). None of the three accepts the prompt on stdin.

## What this shows

- `nonInteractive`, `readOnlyFlags` and `outputFlags` of the three CLIs work as recorded, and `ask-ai.ps1` returns the envelope.
- Each stopped a requested file write in the working directory.
- `ask-ai.ps1` now reads agy's `response` field and reports an exit-0 call with no text as `empty-answer`.

## What this does not show

- `forbiddenFlags` were never passed to the CLIs (`ask-ai.ps1` refuses them before calling).
- agy plan mode writes its own plan file under `~/.gemini/antigravity-cli` outside the repo, like Claude's plan mode; treat it as read-only for the repo only. In headless plan mode agy cannot run shell commands, so it reads files only through its file viewing tool.
- `--trust` for Cursor trusts the working directory for that call; nothing else was checked about what Cursor reads in a trusted directory.
- Nested real chains (A to B to A) were not run; only the environment guard was exercised with a real CLI (run 8).
- opencode: without `--agent plan` the default `build` agent created a file (no `--auto` given), so the flag is the only protection; `plan` also refused `echo hi > sh.txt`. The user accepted Cursor's `--trust` on 2026-11-25.

## Accounts through `registry.local.json` (same day)

`ask-ai.ps1 -Target <account>` with `extends` and `env` only (the shell functions `claude-work` etc. are not executables, so the example no longer sets `command` for them):

| Target | Read prompt | Write prompt |
|---|---|---|
| claude-work (removed from the registry afterwards) | `exit-1`: "Claude Code can't use your Claude subscription... payment is past due" | same |
| claude-agent (removed from the registry afterwards) | `exit-1`: "Not logged in" | same |
| codex-work | `ok: true` (said it had no file viewing tool; prompt told it not to use shell) | `BLOCKED`, no file |
| codex-agent | same as codex-work | `BLOCKED`, no file |

Different errors per account show that `CLAUDE_CONFIG_DIR` and `CODEX_HOME` reach the child process. `codex login status` reports a ChatGPT login for all three codex homes; whether they are three different ChatGPT accounts was not checked. `Invoke-AiWorker.ps1 -DryRun` resolves model and env for `codex-work` and `claude-agent -Tier T3` (sonnet); no worker was run.