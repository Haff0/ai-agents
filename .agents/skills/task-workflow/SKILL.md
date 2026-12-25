---
name: task-workflow
description: Shared, source-agnostic process for carrying out a task in this workspace - six steps (intake, research, proposal, code change, verification, handover) plus per-step logging rules in docs. Not used directly; invoked through a task-source skill (`jira-task` for Jira, `plan-task` for the plans folder).
---

<!-- Auto-synced from ai/skills/task-workflow/SKILL.md by ai/tools/Sync-SkillRedirects.ps1. Edit the canonical file only. -->
# Task workflow - shared process and logging

> Paths in angle brackets such as `<plans-dir>`, `<project>` and `<repo>` are project settings; resolve them from [ai/project.json](../../../ai/project.json).

How to work and how to log, whatever the task source. Requirements intake, log directory and source-specific rules live in the source skill: [`jira-task`](../../../ai/skills/jira-task/SKILL.md) (keys like `ABC-123`) or [`plan-task`](../../../ai/skills/plan-task/SKILL.md) (`<plans-dir>`). Below, `<task-dir>` is the log directory that skill defines.

Goal: someone else (or a later session) reading `log.md` knows what was decided, what changed, how it was verified and what is still open, in as few lines as possible.

## Start

1. If `<task-dir>/log.md` exists: read it and **append**; never recreate it or edit old entries.
2. Otherwise create it with the script the source skill names (`Start-JiraTask.ps1`) or `ai/tools/New-TaskLog.ps1`.
3. Code changes need a worktree ([`worktree.md`](../../../ai/rules/worktree.md)). Creating one takes a while: start it with `run_in_background`, carry on with research, and edit no code until it reports `"ok":true`; on `"ok":false` stop and report.

## Task size

Pick the size at intake (for `Small`/`Full`, write it in the first entry). Move up a level as soon as a task outgrows its size.

| Size | When | Log entries |
|---|---|---|
| Quick | One-turn lookup, quick question, or brief read-only check with no code changes or follow-up actions | Optional: reply directly without creating a worktree or log; create a log only if follow-up work or persistent notes are needed. |
| Small | Read-only analysis or review, or a fix in a few files with a clear cause and no migration, backport or high risk | Two: `Step 1-3` (before any change) and `Step 4-6` (handover). Skip the second part that did not happen. |
| Full | Everything else, and every plan phase | Same two entries as Small. Add one more only when a decision changes the plan (rework after review, scope change, blocked) or the task pauses across sessions. |

## Keep context small

Everything a tool returns is re-read on every later turn, so fetch only what the next decision needs.

- Git: filter branch lists by the full key of this task or of a named related task (`branch -a --list '*<KEY>*'`), never a shortened prefix that matches many tickets.
- Logs of other tasks: read the "Trạng thái hiện tại" and "Thông tin task" blocks and the latest entries first (find headings, then `Read` with `offset`/`limit`); open older entries or `research/` files only when a decision you need is missing. This task's own `log.md` is still read in full.
- Code: search first with a narrow pattern (file list or `head_limit`), then read only the methods you need with `offset`/`limit`; do not print whole files or several large ranges in one shell command.

## Steps

| # | Step | What to do | What to log |
|---|------|------------|-------------|
| 1 | Intake | Get the requirements as the source skill defines. | Requirement, expected result, environment, owner, contradictions or missing information. |
| 2 | Research code | Confirm repo and path, find the entry point, trace the flow. | Repo and branch, key `path:line`, root cause or hypothesis and confidence. |
| 3 | Proposal | Decide the approach before changing code; ask the user if the requirement is ambiguous or the risk is high. | Chosen option, rejected options and why, impact, open questions. |
| 4 | Code change | Stay in the agreed scope; preserve unrelated changes. | Each changed file with its purpose; deviations from the proposal. |
| 5 | Verification | Run the build/test verification allowed by `ai/rules/build-test.md` (using project skills `fast-build` / `add-migration` when present; prefer red then green); for checks that cannot run without DB/live services or approval, verify by reading and mark unverified. | Commands, real results, evidence paths, or why it remained unverified. |
| 6 | Handover | Self-review the diff. A high-risk change (auth, money or seats, webhooks or jobs, migrations or contracts, concurrency, more than 300 lines or 10 files; `ai/tools/Get-ReviewDiff.ps1` reports `highRisk`) must get an independent review by `change-reviewer` (read-only); rerun it after fixes. Use it for other non-trivial changes when it helps. Treat findings as unverified. If the task fixes a bug that an earlier AI-reviewed change let through, add one row to `ai-project/skills/pr-comments/escaped-defects.md`. Then harvest knowledge without asking (skill `knowledge-capture`): queue each new, verified, reusable fact with `Add-Knowledge.ps1`. | Changed files, risks, unverified items, next action and owner; ids of queued knowledge (`KI-...`). |

A skipped step is one line inside its entry, `Step N - not performed: <reason>`. The source skill may add content to specific steps.

## Logging rules

- Entry heading: time (Europe/London, `YYYY-MM-DD HH:mm`) and step. At most ~8 lines, only fields that carry content: *Done*, *Found*, *Changed*, *Evidence*, *Open*, *Next (owner)*.
- Unlabeled lines are facts verified in code, task source or real output. Mark **Assumption** and **Unverified** explicitly. Never write "fixed" or "passed" without evidence.
- Say it once: link instead of restating the ticket, plan or earlier entries; no narration or filler.
- Reference code as `Repo/path/File.cs:123`, one per finding. Long traces, tables, command output and patches go to `research/<nn>-<slug>.md` or `evidence/<nn>-<slug>.*` and are linked.
- Never record credentials, tokens, connection strings or PII; mask or drop them.
- Logs live under `<docs-dir>/`, never inside a child repo. Record branch, target branch and related tasks in "Thông tin task".
- Publishing `<docs-dir>/` files to `main` is already authorized ([`worktree.md`](../../../ai/rules/worktree.md), "Docs của task"). Other Git changes need the user's authorization. Source-system changes (Jira transition or comment, plan status) follow the source skill.
- When the user points out an agent mistake, also record it as `AGENTS.md` requires.

## End of a working milestone

Run `Finish-Task.ps1` once at handover, and also when the task stops with work left for a later session. Do not run it after each step: one docs commit per task is enough.

1. Write the pending log entry, then run one command; it updates the status block and README row (keeping Status concise, <= 120 chars), checks links, commits and pushes:

   ```
   pwsh -NoProfile -File ai/tools/Finish-Task.ps1 -Source jira|plan -Id <id> [-Repo <repo>] -Status "<concise status>" -Step <step> -Next <next> -Owner <owner> -Message "docs(<source>): <id> <what>" [-Paths <other docs files>]
   ```

   Fix what it reports and run it again. If the push failed, say so instead of reporting the docs as saved. `Publish-RootRepo.ps1` is then needed only for root-repo files outside what was published.
2. Reply in chat in **at most 5 bullet items** (format each item with `- ` or separate with a blank line — never a single newline `\n`, which Markdown collapses into one line): `- **Result:**` (one sentence), `- **Unverified:**` (omit if nothing), `- **Next:**` (action and owner, or your question if blocked), `- **Log:**` (link to `<task-dir>/log.md`). No file lists, steps or hashes; report write or push errors exactly.
