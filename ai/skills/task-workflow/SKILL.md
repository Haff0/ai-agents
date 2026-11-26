---
name: task-workflow
description: Shared, source-agnostic process for carrying out a task in this workspace - six steps (intake, research, proposal, code change, verification, handover) plus per-step logging rules in docs. Not used directly; invoked through a task-source skill (`jira-task` for Jira, `plan-task` for the plans folder).
---

# Task workflow - shared process and logging

> Paths in angle brackets such as `<plans-dir>`, `<project>` and `<repo>` are project settings; resolve them from [ai/project.json](../../project.json).

This skill defines **how to work** and **how to log**, regardless of where the task comes from. Source-specific parts (how to get the requirements at the Intake step, the log directory, source-specific rules) live in the source skill:

| Task source | Skill | Log directory |
|---|---|---|
| Jira (keys like `ABC-123`) | [`jira-task`](../jira-task/SKILL.md) | `<jira-tasks-dir>/jt-<repo>/<key>/` |
| Plans folder (`001-ai-cli-runner`...) | [`plan-task`](../plan-task/SKILL.md) | `<plan-tasks-dir>/jt-<project>/<plan-id>/` |

Below, `<task-dir>` is the log directory defined by the source skill and `<root>` is that source's root directory (`<jira-tasks-dir>` or `<plan-tasks-dir>`).

Every task has its own log directory, split by repo with the `jt-<Repo>` prefix. The log is written **while working**, not batched at the end. Chat is only a short summary with a link to the file; the full record must live in docs.

Goal: someone else (or a later session) reading `log.md` knows what was decided, what changed, how it was verified, and what is still open - in as few lines as possible.

## Output budget (applies to chat replies, log entries and handover)

Brevity is a hard requirement, not a style preference. Short and complete beats long and thorough.

- **Say it once.** Never restate the plan, the ticket, the task header or earlier entries; link to them. Never narrate steps you did not need to take ("I read X, then Y...") - log only what changes a decision or a conclusion.
- **No filler.** No preamble, no recap of the process, no closing summary of what the log already says, no hedging paragraphs.
- **Sentences, not scaffolding.** Prefer one line per point. A table or sub-bullets only when they are shorter than the prose they replace.
- **Detail goes to files.** Traces, call graphs, file lists beyond ~5 entries, comparison tables, command output and patches go to `research/` or `evidence/` and are linked, never pasted.
- **Skipped means one line.** A step not performed is logged as `Step N - not performed: <reason>` (or merged into the neighbouring entry), never as an empty entry.

## Before starting

1. Read `AGENTS.md` and `<lessons-dir>/LESSONS.md` (CLAUDE.md already requires this).
   Choose the checkout using [`../../rules/worktree.md`](../../rules/worktree.md) and the project worktree policy it points to (`worktreePolicy` in `ai/project.json`): the standing rule there says everything under `<docs-dir>/` (logs, plans, research, evidence, indexes) is always written directly on `main` and always committed and pushed to `origin/main`; implementation changes (code, tests, scripts, runtime config, migrations) still need a worktree. Apply this and the rule's Git checks even when the task also contains code work.
2. If `<task-dir>/log.md` already exists: read all of it and **append**; do not recreate it and do not edit old entries.
3. If it does not exist: run `pwsh ai/tools/New-TaskLog.ps1 -Source plan|jira -Id <id> [-Repo <repo>] -Title <title> -Request <text>`. It creates the directory and `log.md` from `ai/tools/templates/task-log.md` and adds the row to `<root>/README.md`; then fill in the "Thông tin task" details.
4. Large tasks with several workstreams/agents: additionally use the `engineering-director` skill (`<handoff-dir>/<slug>/`) and link to it from `log.md`. That skill still applies to the per-step log.
5. If the task will change code, start `pwsh ai/tools/New-TaskWorktree.ps1 ...` with `run_in_background` right away and carry on with Intake and research; do not poll, and do not edit code until its completion notice shows `"ok":true` (see `ai/rules/worktree.md`).

## Steps (each step = one entry in `log.md`)

| # | Step | What to do | What to log |
|---|------|------------|-------------|
| 1 | Intake | Get the requirements from the task source **as defined by the source skill** (Jira or plan file). | Requirement summary, expected result, environment/scope, owner, contradictions/missing information. |
| 2 | Research code | Identify repo/path (`Test-Path`, `git -C <repo> rev-parse --show-toplevel`, `status --short`), find the entry point, trace the flow. | Repo + branch, files read (`path:line`), flow found, root cause/hypothesis and confidence level. |
| 3 | Proposal | Decide the approach **before changing code**; ask the user if the requirement is ambiguous or the risk is high. | Chosen option, rejected options and why, impact scope, open questions. |
| 4 | Code change | Change only within the agreed scope; preserve the user's unrelated changes. | Each changed file: repo, path, purpose, main function/class. Note any deviation from the proposal. |
| 5 | Verification | Re-run the case. Whether a build or test may run is decided only by `ai/rules/build-test.md`; when none may, verify by reading the code. When the project has a `fast-build` skill (`ai-project/skills/fast-build/SKILL.md`), run builds and tests in the `fast-build-<task>` worktree that skill describes, not in the task worktree. When the task needs an EF migration and the project has an `add-migration` skill (`ai-project/skills/add-migration/SKILL.md`), add it as that skill describes. Prefer reproducing the failure (red) then green. | Commands run, real results (pass/fail, counts, errors), log/evidence paths. If it could not be run, state why. |
| 6 | Review / handover | Self-review the diff and check for anything missed. If the change is non-trivial, offer once an independent review by `change-reviewer` (read-only; run it only when the user says yes; policy `ai/rules/agent-usage.md`) and treat its findings as unverified data. For plan tasks the plan-group check runs inside `Publish-Docs.ps1` (no subagent needed); see `ai/rules/plan-groups.md`. | Final list of changed files, remaining risks, unverified items, next action + owner. |

Not every task goes through all 6 steps (e.g. analysis-only stops after steps 2-3). If a step is skipped, log "not performed" with the reason. Steps can be revisited (more research after a change) - add a new entry, never overwrite. The source skill may add content to log at specific steps.

## Logging rules

- **Log after each chunk of work**, before moving on. Adjacent steps with little to say share one entry (`Step 2-3`). New entries go at the **end** of `log.md` (append-only). To correct something, add a new entry referencing the old one.
- **Entry size: at most ~8 lines.** Heading: time (Europe/London, `YYYY-MM-DD HH:mm`) and step. Body: only the lines that carry content, drawn from: *Done*, *Found*, *Changed*, *Evidence*, *Open*, *Next (owner)*. Omit empty fields; do not write "none".
- **Labels only on exceptions.** An unlabeled line is a Fact (verified in code/task source/real run output). Mark only **Assumption** (inference) and **Unverified** explicitly. Never write "fixed/passed" without evidence.
- Reference code as `Repo/path/File.cs:123`; one reference per finding, not a file inventory. Do not paste code unless a single line is the finding.
- Long content (detailed traces, comparison tables, build/test logs, patches) goes into separate files in the same task directory, linked from `log.md`:
  - `research/<nn>-<slug>.md` for long research/traces.
  - `evidence/<nn>-<slug>.log` or `.patch` for command output and diffs.
- Never record credentials, tokens, connection strings or PII (including from task-source data or the DB). Mask or drop them.
- Git conventions (branch names, commit messages, PR titles, target branch) are defined by the source skill, not shared. Record branch, target branch and parent/related tasks (as the source skill defines them) in the "Thông tin task" (task info) section of the log.
- Process docs live under the docs root (`<docs-dir>`), never inside a child repo.
- Stage, commit and push of everything under `<docs-dir>/` to `main` is already authorized by the standing rule in the project worktree policy (`worktreePolicy` in `ai/project.json`); do not request permission again for that scope, and do not finish a task with docs left uncommitted or unpushed. Other Git mutations (code branches, merges, pushes outside `<docs-dir>/`) require the relevant user authorization. Log every operation performed (commit hash, push result). Status changes in the source system (Jira transition/comment, plan status) follow the source skill's rules.
- When the user points out an agent mistake in a task, besides fixing it, record it in `<lessons-dir>/corrections.log.md` as required by `AGENTS.md`.

## End of every working turn

1. Update the **"Trạng thái hiện tại"** (current status) section at the top of `log.md` and the matching row in `<root>/README.md` with `pwsh ai/tools/Set-TaskStatus.ps1 -Source ... -Id ... -Status ... -Step ... -Next ... -Owner ...`. Updates in the source system (if any) follow the source skill.
2. Check relative links and anchors with `pwsh ai/tools/Test-LogLinks.ps1` (no arguments checks the changed logs); fix anything it reports.
3. **Commit and push the docs to `main`** with `pwsh ai/tools/Publish-Docs.ps1 -Paths <task files under the docs dir> -Message <msg> -LogFile <log.md>`; it also runs the plan-group step, and records the hash and push result in the log. Manual equivalent: stage only this task's files under `<docs-dir>/` (never `git add -A`), commit, then `git push origin main` following `ai/rules/worktree.md` (fetch first, no force). Record the commit hash and the real push result in the log; if the push failed, say so instead of reporting the docs as saved.
4. Reply in chat in **at most 5 lines**, nothing before or after them:
   - `Result:` the outcome in one sentence.
   - `Unverified:` what was not run or checked (omit if nothing).
   - `Next:` the next action and its owner (omit if none; ask the user's question here if blocked).
   - `Log:` link to `<task-dir>/log.md` (plus new files only if the user must open them).

   Do not list changed files, steps taken, commit hashes or push output in chat; they are in the log. Exception: report an exact error when writing a file or pushing failed; never say it was saved.
