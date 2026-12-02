---
name: task-workflow
description: Shared, source-agnostic process for carrying out a task in this workspace - six steps (intake, research, proposal, code change, verification, handover) plus per-step logging rules in docs. Not used directly; invoked through a task-source skill (`jira-task` for Jira, `plan-task` for the plans folder).
---

# Task workflow - shared process and logging

> Paths in angle brackets such as `<plans-dir>`, `<project>` and `<repo>` are project settings; resolve them from [ai/project.json](../../project.json).

How to work and how to log, whatever the task source. Requirements intake, log directory and source-specific rules live in the source skill: [`jira-task`](../jira-task/SKILL.md) (keys like `ABC-123`) or [`plan-task`](../plan-task/SKILL.md) (`<plans-dir>`). Below, `<task-dir>` is the log directory that skill defines.

Goal: someone else (or a later session) reading `log.md` knows what was decided, what changed, how it was verified and what is still open, in as few lines as possible.

## Start

1. If `<task-dir>/log.md` exists: read it and **append**; never recreate it or edit old entries.
2. Otherwise create it with the script the source skill names (`Start-JiraTask.ps1`) or `ai/tools/New-TaskLog.ps1`.
3. Code changes need a worktree ([`worktree.md`](../../rules/worktree.md)). Creating one takes a while: start it with `run_in_background`, carry on with research, and edit no code until it reports `"ok":true`; on `"ok":false` stop and report.
4. Large tasks with several workstreams or agents: also use the `engineering-director` skill and link it from `log.md`.

## Task size

Pick the size at intake and write it in the first entry. Move to full as soon as a task outgrows small.

| Size | When | Log entries |
|---|---|---|
| Small | Read-only analysis or review, or a fix in a few files with a clear cause and no migration, backport or high risk | Two: `Step 1-3` (before any change) and `Step 4-6` (handover). Skip the second part that did not happen. |
| Full | Everything else, and every plan phase | One per step, written before moving on; adjacent short steps may share one |

## Steps

| # | Step | What to do | What to log |
|---|------|------------|-------------|
| 1 | Intake | Get the requirements as the source skill defines. | Requirement, expected result, environment, owner, contradictions or missing information. |
| 2 | Research code | Confirm repo and path, find the entry point, trace the flow. | Repo and branch, key `path:line`, root cause or hypothesis and confidence. |
| 3 | Proposal | Decide the approach before changing code; ask the user if the requirement is ambiguous or the risk is high. | Chosen option, rejected options and why, impact, open questions. |
| 4 | Code change | Stay in the agreed scope; preserve unrelated changes. | Each changed file with its purpose; deviations from the proposal. |
| 5 | Verification | Re-run the case. Whether a build or test may run is decided only by `ai/rules/build-test.md`; otherwise verify by reading. When the project has a `fast-build` skill (`ai-project/skills/fast-build/SKILL.md`), run builds and tests in the `fast-build-<task>` worktree it describes. When the task needs an EF migration and the project has an `add-migration` skill (`ai-project/skills/add-migration/SKILL.md`), add it as that skill describes. Prefer red then green. | Commands, real results, evidence paths, or why it was not run. |
| 6 | Handover | Self-review the diff. For a non-trivial change offer once an independent review by `change-reviewer` (read-only, only if the user says yes; `ai/rules/agent-usage.md`) and treat findings as unverified. | Changed files, risks, unverified items, next action and owner. |

A skipped step is one line, `Step N - not performed: <reason>`, or is merged into the neighbouring entry. Revisiting a step adds a new entry. The source skill may add content to specific steps.

## Logging rules

- Entry heading: time (Europe/London, `YYYY-MM-DD HH:mm`) and step. At most ~8 lines, only fields that carry content: *Done*, *Found*, *Changed*, *Evidence*, *Open*, *Next (owner)*.
- Unlabeled lines are facts verified in code, task source or real output. Mark **Assumption** and **Unverified** explicitly. Never write "fixed" or "passed" without evidence.
- Say it once: link instead of restating the ticket, plan or earlier entries; no narration or filler.
- Reference code as `Repo/path/File.cs:123`, one per finding. Long traces, tables, command output and patches go to `research/<nn>-<slug>.md` or `evidence/<nn>-<slug>.*` and are linked.
- Never record credentials, tokens, connection strings or PII; mask or drop them.
- Logs live under `<docs-dir>/`, never inside a child repo. Record branch, target branch and related tasks in "Thông tin task".
- Publishing `<docs-dir>/` files to `main` is already authorized ([`worktree.md`](../../rules/worktree.md), "Docs của task"). Other Git changes need the user's authorization. Source-system changes (Jira transition or comment, plan status) follow the source skill.
- When the user points out an agent mistake, also record it as `AGENTS.md` requires.

## End of every working turn

1. Write the pending log entry, then run one command; it updates the status block and README row, checks links, commits, pushes and records the result in the log:

   ```
   pwsh ai/tools/Finish-Task.ps1 -Source jira|plan -Id <id> [-Repo <repo>] -Status <status> -Step <step> -Next <next> -Owner <owner> -Message "docs(<source>): <id> <what>" [-Paths <other docs files>]
   ```

   Fix what it reports and run it again. If the push failed, say so instead of reporting the docs as saved. `root-git-pusher` is then needed only for root-repo files outside what was published.
2. Reply in chat in **at most 5 bullet items** (format each item with `- ` or separate with a blank line — never a single newline `\n`, which Markdown collapses into one line): `- **Result:**` (one sentence), `- **Unverified:**` (omit if nothing), `- **Next:**` (action and owner, or your question if blocked), `- **Log:**` (link to `<task-dir>/log.md`). No file lists, steps or hashes; report write or push errors exactly.
