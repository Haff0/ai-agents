# Work split for plans 056, 073-077 (who does what)

Note 2026-11-25: the accounts claude-agent and claude-work were removed from this machine's egistry.local.json (not logged in, subscription past due). The writer and reviewer assignments below that name them are out of date and must be reassigned before this batch is run.

Revised 2026-11-15: almost all writing is done by the two Claude accounts (`claude-agent`, `claude-work`); Codex (free) only does a few light steps and reviews. Machine-specific launch facts stay in `registry.local.json` (git-ignored); this file is the human-readable split, made from the phase tables of the five plans.

The orchestrator (paid `claude`, the interactive session) only dispatches, reads `diff --stat`, test results and findings, and decides the next step; it writes no feature code. Writers run through `ai/tools/Invoke-AiWorker.ps1` in one worktree per task; reviewers run through `ai/tools/ask-ai.ps1 -Target <name>`, taking the names in order from the matching route in `registry.local.json`. There is no daily call limit; the orchestrator moves to the next name of the route when a CLI answers with a rate-limit or quota error. At most 4 delegated agents run at once (`agent-usage.md`); one account may run 2 threads, each in its own worktree and sharing that account's quota.

## What the plans' dependencies say

- 056 Phases 2 (shared components) and 3 (identity, permissions) gate everything. 056 Phases 4-10 are separate pages that depend only on 2 and 3.
- 073 is the hub: 074 Phase 2 needs 073 Phases 0-1; 075 Phase 2 needs 073 Phase 2 (chat) and 056 Phases 9-10.
- 074 Phase 0 needs 056 Phases 4 and 11. 075 Phases 0-1 need only 056 Phases 2 and 3.
- 077 comes last; its Phase 2 (live acceptance on real services) is for the user, not for a CLI.
- 056's phase list shows a stray "Phase 16 - Kênh chat" row that belongs to 073 Phase 2; ignore it.

## Roles

| Target | Role | Used for |
|---|---|---|
| `claude` (paid) | orchestrator | dispatch and final check only |
| `claude-agent` | `implement-heavy` | foundation and the hub: 056 Phases 0-3, 073 Phases 0-2, then 074 and 077 Phase 0 |
| `claude-work` | `implement-heavy`, `review-of-codex` | the page work: 056 Phases 4, 5, 9, 10, 11 and 075 (all phases), then 077 Phase 0 mobile/a11y if `claude-agent` is busy; reviews anything Codex wrote |
| `codex`, `codex-work`, `codex-agent` | `implement-light`, `review-of-claude` | light steps only (below) and the independent review of every Claude-written task |

Light steps for Codex (simple, template-like, low risk): 056 Phase 6 (project memory page), 056 Phase 7 (maintenance schedule page), 056 Phase 8 (notification subscriptions page), 077 Phase 1 (docs, runbook, deploy config text). Everything else is Claude.

## Waves (each wave starts when the previous one is merged, built and tested)

| Wave | Task | Writer | Reviewer route |
|---|---|---|---|
| 1 (serial) | 056 Phases 0-3 | `claude-agent` | `review-of-claude` (Codex), plus one `claude-work` check of the shared components |
| 2 (max 4 at once) | 073 Phases 0-2 | `claude-agent` | `review-of-claude` |
| | 056 Phases 4, 5, 9, 10 | `claude-work` (thread 1) | `review-of-claude` |
| | 056 Phase 11 and 075 Phases 0-1 | `claude-work` (thread 2) | `review-of-claude` |
| | 056 Phases 6, 7, 8 (one after another) | `codex` | `review-of-codex` (`claude-work`) |
| 3 (parallel) | 074 Phases 0-2 (needs 056 Phases 4, 11 and 073 Phases 0-1) | `claude-agent` | `review-of-claude` |
| | 075 Phase 2, inbox (needs 073 Phase 2 and 056 Phases 9-10) | `claude-work` | `review-of-claude` |
| 4 | 077 Phase 0: a11y, mobile, performance, error states, CSP | `claude-agent` | `review-of-claude` |
| | 077 Phase 1: docs, runbook, deploy config | `codex-agent` | `review-of-codex` |
| 5 (user) | 077 Phase 2: live acceptance | the user | - |

Why Codex reviews Claude's code: all writers are Claude now, so a different AI family is the only independent check. Reviewing Claude with Claude is a fallback, not the default.

Wave 2 writers all register routes and menu entries: merge their branches one at a time and let `claude-work` resolve conflicts; if two writers need the same file, run them in order.

## Routes in `registry.local.json`

`implement-heavy` (claude-agent, claude-work), `implement-light` (codex x3), `review-of-claude` (codex-work, codex-agent, codex), `review-of-codex` (claude-work, claude-agent). Writers are chosen by name in `Invoke-AiWorker.ps1 -Target`; review routes are lists of target names that the orchestrator walks, one `ask-ai.ps1 -Target` call at a time.

## Limits

- Smoke test 2026-11-15 (one tiny task per worker, throwaway worktrees): `claude-agent` and `claude-work` (two threads at once) wrote the file, ran `dotnet --version` and committed, 31-37 s each; `codex` wrote the file and ran `dotnet` (10.0.300) in 81 s but could not `git commit` (the sandbox cannot create the worktree's index lock outside its workspace), so the orchestrator must stage and commit Codex's work. Codex also changed the requested text slightly (added a period). Codex quality for writing in this repo is unmeasured: try one light step first and move it to `claude-work` if the result needs heavy fixing.
- Two Claude accounts share their own quotas; with no daily limit set, a worker that hits a quota error stops half-done, so workers commit in small steps.
- Workers never push or merge; the user approves that.
- 058, 055, 010 and 042 are not done; screens that depend on their APIs must hide the missing source, not invent endpoints.
