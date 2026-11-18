---
name: task-workflow
description: Shared, source-agnostic process for carrying out a task in this workspace - six steps (intake, research, proposal, code change, verification, handover) plus per-step logging rules in docs. Not used directly; invoked through a task-source skill (`jira-task` for Jira, `plan-task` for the plans folder).
---

# Task workflow - shared process and logging

> Paths in angle brackets such as `<plans-dir>`, `<project>` and `<repo>` are project settings; resolve them from [ai/project.json](../../project.json).

This skill defines **how to work** and **how to log**, regardless of where the task comes from. Source-specific parts (how to get the requirements at the Intake step, the log directory, source-specific rules) live in the source skill:

| Task source | Skill | Log directory |
|---|---|---|
| Jira (keys like `YT-2597`, `DEP-308`...) | [`jira-task`](../jira-task/SKILL.md) | `<jira-tasks-dir>/jt-<repo>/<key>/` |
| Plans folder (`001-ai-cli-runner`...) | [`plan-task`](../plan-task/SKILL.md) | `<plan-tasks-dir>/<plan-id>/` |

Below, `<task-dir>` is the log directory defined by the source skill and `<root>` is that source's root directory (`<jira-tasks-dir>` or `<plan-tasks-dir>`).

Every task has its own log directory, defined by the source skill (Jira tasks are split by repo with the `jt-<repo>` prefix; plan tasks are keyed by plan id). The log is written **while working**, not batched at the end. Chat is only a short summary with a link to the file; the full record must live in docs.

Goal: someone else (or a later session) reading `log.md` knows what was read, what was researched, which code was changed, how it was verified, and what is still open.

## Before starting

1. Read `AGENTS.md` and `<lessons-dir>/LESSONS.md` (CLAUDE.md already requires this).
   Choose the checkout using [`../../rules/worktree.md`](../../rules/worktree.md) and the project worktree policy it points to (`worktreePolicy` in `ai/project.json`): the standing rule there says everything under `<docs-dir>/` (logs, plans, research, evidence, indexes) is always written directly on `main` and always committed and pushed to `origin/main`; implementation changes (code, tests, scripts, runtime config, migrations) still need a worktree. Apply this and the rule's Git checks even when the task also contains code work.
2. If `<task-dir>/log.md` already exists: read all of it and **append**; do not recreate it and do not edit old entries.
3. If it does not exist: create the directory from `<root>/_template/log.md`, fill in the header, and add a row to the table in `<root>/README.md`.
4. Large tasks with several workstreams/agents: additionally use the `engineering-director` skill (`<handoff-dir>/<slug>/`) and link to it from `log.md`. That skill still applies to the per-step log.

## Steps (each step = one entry in `log.md`)

| # | Step | What to do | What to log |
|---|------|------------|-------------|
| 1 | Intake | Get the requirements from the task source **as defined by the source skill** (Jira or plan file). | Requirement summary, expected result, environment/scope, owner, contradictions/missing information. |
| 2 | Research code | Identify repo/path (`Test-Path`, `git -C <repo> rev-parse --show-toplevel`, `status --short`), find the entry point, trace the flow. | Repo + branch, files read (`path:line`), flow found, root cause/hypothesis and confidence level. |
| 3 | Proposal | Decide the approach **before changing code**; ask the user if the requirement is ambiguous or the risk is high. | Chosen option, rejected options and why, impact scope, open questions. |
| 4 | Code change | Change only within the agreed scope; preserve the user's unrelated changes. | Each changed file: repo, path, purpose, main function/class. Note any deviation from the proposal. |
| 5 | Verification | Re-run the case; build and test only when the user explicitly asked (`ai/rules/build-test.md`), otherwise verify by reading the code. Prefer reproducing the failure (red) then green. | Commands run, real results (pass/fail, counts, errors), log/evidence paths. If it could not be run, state why. |
| 6 | Review / handover | Self-review the diff and check for anything missed. For plan tasks also have a background subagent run the plan-group check (do not wait for it) from `ai/rules/plan-groups.md` and report only its output. | Final list of changed files, remaining risks, unverified items, next action + owner. |

Not every task goes through all 6 steps (e.g. analysis-only stops after steps 2-3). If a step is skipped, log "not performed" with the reason. Steps can be revisited (more research after a change) - add a new entry, never overwrite. The source skill may add content to log at specific steps.

## Logging rules

- **Log immediately after each step**, before moving to the next. New entries go at the **end** of `log.md` (append-only). To correct something, add a new entry referencing the old one.
- Each entry uses the template block: time (Europe/London, `YYYY-MM-DD HH:mm`), step, work done, findings, code changes, evidence, open questions, next step.
- Clearly separate **Fact** (verified in code/task source/real run output), **Assumption** (inference) and **Unverified**. Never write "fixed/passed" without evidence.
- Reference code as `Repo/path/File.cs:123` plus the function name; do not paste whole files. Paste at most a few lines of important code.
- Long content (detailed traces, comparison tables, build/test logs, patches) goes into separate files in the same task directory, linked from `log.md`:
  - `research/<nn>-<slug>.md` for long research/traces.
  - `evidence/<nn>-<slug>.log` or `.patch` for command output and diffs.
- Never record credentials, tokens, connection strings or PII (including from task-source data or the DB). Mask or drop them.
- Git conventions (branch names, commit messages, PR titles, target branch) are defined by the source skill, not shared. Record branch, target branch and parent/related tasks (as the source skill defines them) in the "Thông tin task" (task info) section of the log.
- Process docs live under the docs root (`<docs-dir>`), never inside a child repo.
- Stage, commit and push of everything under `<docs-dir>/` to `main` is already authorized by the standing rule in the project worktree policy (`worktreePolicy` in `ai/project.json`); do not request permission again for that scope, and do not finish a task with docs left uncommitted or unpushed. Other Git mutations (code branches, merges, pushes outside `<docs-dir>/`) require the relevant user authorization. Log every operation performed (commit hash, push result). Status changes in the source system (Jira transition/comment, plan status) follow the source skill's rules.
- When the user points out an agent mistake in a task, besides fixing it, record it in `<lessons-dir>/corrections.log.md` as required by `AGENTS.md`.

## End of every working turn

1. Update the **"Trạng thái hiện tại"** (current status) section at the top of `log.md` (status, current step, next action) and the matching row in `<root>/README.md`. Updates in the source system (if any) follow the source skill.
2. Check that relative links in the log point to files that were actually saved.
3. **Commit and push the docs to `main`**: stage only this task's files under `<docs-dir>/` (never `git add -A`), commit, then `git push origin main` following the project worktree policy (fetch first, no force). Record the commit hash and the real push result in the log; if the push failed, say so instead of reporting the docs as saved.
4. Reply briefly in chat: main result + link to `<task-dir>/log.md` and any new files. If writing a file failed, report the exact error; never say it was saved.
