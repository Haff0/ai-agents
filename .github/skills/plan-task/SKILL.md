---
name: plan-task
description: Use when the user gives a plan number/name or phase from <plans-dir> (such as 001-ai-cli-runner, 007-cost-tracking-and-budget) and asks to read, research, analyze, implement or review it. Contains only the plans-specific parts (intake from the plan file, plan conventions, log directory); the 6-step process and logging rules live in the `task-workflow` skill.
---

<!-- Auto-synced from ai/skills/plan-task/SKILL.md by ai/tools/Sync-SkillRedirects.ps1. Edit the canonical file only. -->
# Plan task - the task source is the `<plans-dir>` folder

> Paths in angle brackets such as `<plans-dir>`, `<project>` and `<repo>` are project settings; resolve them from [ai/project.json](../../../ai/project.json).

**You must read and follow [`task-workflow`](../../../ai/skills/task-workflow/SKILL.md)** for the 6-step process and logging rules. This file only adds the plans-specific parts.

A task is one plan, or one or more phases of that plan. The source of truth is `<plans-dir>/`: `README.md` (index + conventions), `_template.md` (skeleton), `<group>/NNN-kebab-name/NNN-kebab-name.md` (each plan, one folder per plan with its overview and diagrams).

## Checkout and local Git permissions

Follow [`../../rules/worktree.md`](../../../ai/rules/worktree.md) and the project worktree policy it points to (`worktreePolicy` in `ai/project.json`). Plan files, overviews, diagrams, logs, indexes and every other file under `<docs-dir>/` are edited directly on `main` and must be committed **and pushed to `origin/main`** in the same task under its standing authorization; do not ask again, do not create a worktree for these files, and never leave them only in a worktree branch. Check the actual checkout and diff, preserve unrelated changes, and record where the work happened plus the commit hash and push result. Implementation code, tests, scripts, runtime/deployment configuration and migrations still use a worktree; split mixed changes and land the documentation part on `main` first or alongside.

## Log directory

`<plan-tasks-dir>/jt-<project>/<plan-id>/`, where `<plan-id>` is the plan file name without `.md` (for example `<plan-tasks-dir>/jt-<project>/007-cost-tracking-and-budget/`).

- `<root>` = `<plan-tasks-dir>`
- Template: `ai/tools/templates/task-log.md` (used by `New-TaskLog.ps1`)
- Tracking table: `<plan-tasks-dir>/README.md`

## Step 1 - Intake from the plan

Read `<plans-dir>/README.md` (conventions, index, plan-closing notes) and the assigned plan file. In the plan, read: status ("Trạng thái"), dependencies ("Phụ thuộc"), goal ("Mục tiêu"), scope ("Phạm vi", in/out), design ("Thiết kế"), phases (work, files/projects touched, verification, estimated complexity), definition of done ("Tiêu chí hoàn thành"), risks ("Rủi ro") and the change log ("Nhật ký thay đổi"). Also read the dependency plans and the plan's row in the index.

Log (3-5 lines, do not copy the plan): the assigned phase/scope, DoD ticked vs open (counts, not the list), plan-vs-code contradictions, dependency plans not yet `done`.

## Additions to the remaining steps

When plan editing is authorized, follow [plan-customer-overview](../../../ai/skills/plan-customer-overview/SKILL.md) to create a missing companion or synchronize the existing one whenever the plan is changed. This applies to implementation work that updates phases, DoD, status, dependencies, or verification evidence. Read-only research/review only reports a missing or stale overview; it does not authorize writing one. Keep the existing six task steps and diagram decisions unchanged.

| Step | Addition for plans |
|---|---|
| 2 Research code | Follow the phase's "files/projects touched" section; record differences between the plan and the real code. |
| 3 Proposal | Decide which phase to do; if the scope of an `approved` plan must change, agree the change here and note the intended entry for the plan's change log ("Nhật ký thay đổi"). |
| 5 Verification | Run exactly the command/behaviour in the phase's verification section. |
| 6 Handover | Check every DoD item against evidence. Log only the DoD items that changed or are still open and the verification still missing (real CLI, CI, DB...), not the full checklist. If the plan changed, create/synchronize its customer overview, backlinks, and catalog entry in the same handover. |

## Diagrams (`<diagram-dir>/`)

Diagram handling lives in [references/diagrams.md](../../../ai/skills/plan-task/references/diagrams.md). Read it only when the plan has a "Diagram" section, diagrams already exist for the phase, or the user asks to draw one. Where a diagram exists it is the contract for implementation, and diagram and code change together.

## Plans-specific rules (from `<plans-dir>/README.md`)

- Changing the scope of a plan after it is `approved` must be recorded in the plan's change log ("Nhật ký thay đổi"); never edit silently.
- Do not tick a DoD checkbox that has not been verified; `done` is not proof of production acceptance - state the missing verification in the plan.
- Plan status values: `draft | approved | in-progress | done | abandoned`. Change the plan status and the index row only when the user asks or when the DoD is genuinely met, and record the reason in the change log.
- A plan says *what to do / when it is done*, it does not assign work to a specific AI (that belongs to the orchestration flow, `agent-orchestrator`). For large tasks with several workstreams also use the `engineering-director` skill, linked from `log.md`.
- Jira git conventions (the project's `git-conventions` skill, if any) do not apply to plans. For implementation worktrees, use the plan branch convention in the project worktree policy (`worktreePolicy` in `ai/project.json`); documentation work needs no branch or PR: it goes straight to `main` and is pushed under the standing rule. Do not ask again for its stage/commit/push permission; other Git operations require the relevant authorization. Record dependency plans and related plans in the "Thông tin task" (task info) section.
- Process docs (logs) live under `<plan-tasks-dir>/`; the plan files themselves live in `<plans-dir>/`.

## End of turn

Finish the plan file, overview, index and diagram edits listed below first, then follow "End of every working turn" in `task-workflow`: `pwsh ai/tools/Finish-Task.ps1 -Source plan -Id <plan-id> ... -Paths <other changed docs files>`. It updates the task row, includes the plan folder, runs `plan-groups.py --only <plan-id> --apply` when needed, commits and pushes, with no subagent. Pass changed files outside the task and plan folders (plan index, overview catalog, diagram index) in `-Paths`. Only if that script cannot be used: run `python ai/tools/plan-groups.py --check` yourself (and `--apply` if it reports a plan in the wrong group), record one line in the log (`plan-groups: OK` or the moves made) and mention it in chat only if it moved a plan or reported an error. No subagent is used for this unless the user allows it (policy: [`agent-usage.md`](../../../ai/rules/agent-usage.md); script details: [the shared rule](../../../ai/rules/plan-groups.md)). Skipping this leaves the plan in the wrong folder. If the phase/DoD genuinely changed, update the plan file and its change log (and the `<plans-dir>/README.md` index when the status changes). If a diagram was added or changed, update `<diagram-dir>/README.md` too. The chat reply follows the 5-line format in `task-workflow`; its `Log:` link is `<plan-tasks-dir>/jt-<project>/<plan-id>/log.md`, plus the diagram file only if one was created or changed.

Whenever the plan file was edited, create or refresh `<plans-dir>/<group>/<plan-id>/overview.md` before ending the turn, add the plan header backlink and `overviews/README.md` catalog entry, and link both documents in the log's handover entry (not in chat). Preserve source status and explicitly separate intended capabilities from verified readiness; `done` is not production acceptance.

## Scripted helpers (no AI tokens)

- Step 1 intake: run `python ai/tools/Get-PlanDigest.py <id>` first. It prints status, dependency plans with their statuses, phase table, DoD ticked/open and the last change-log row as JSON; open the plan file only for the parts you actually need.
- Index consistency: `python ai/tools/Check-PlanIndex.py` (add `--fix` to repair link paths and status cells of existing rows) checks the plans index, header overview backlinks and the overviews catalog.
- Worktree: `pwsh ai/tools/New-TaskWorktree.ps1 -Slug <slug> -Plan <id>` and `pwsh ai/tools/Remove-TaskWorktree.ps1 -Slug <slug> -Branch <branch>`.
- **Run the worktree creation in the background when the task will change code.** Creating a checkout of a large repo takes several seconds, and Intake (the plan digest, reading the plan, research) does not need it. So: as soon as you know the task needs a worktree, start `New-TaskWorktree.ps1` with `run_in_background` and keep doing Step 1-2. Do not poll. Do not edit any code file until the completion notice arrives and shows `"ok":true`; if it shows `"ok":false`, stop and report the error. Record the checkout line from its output in the log. Docs-only tasks need no worktree. Never start `Finish-Task.ps1`, `Publish-Docs.ps1` or `plan-groups.py --apply` in the background: you need their result and they move files.
