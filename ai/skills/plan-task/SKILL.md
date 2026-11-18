---
name: plan-task
description: Use when the user gives a plan number/name or phase from <plans-dir> (such as 001-ai-cli-runner, 007-cost-tracking-and-budget) and asks to read, research, analyze, implement or review it. Contains only the plans-specific parts (intake from the plan file, plan conventions, log directory); the 6-step process and logging rules live in the `task-workflow` skill.
---

# Plan task - the task source is the `<plans-dir>` folder

> Paths in angle brackets such as `<plans-dir>`, `<project>` and `<repo>` are project settings; resolve them from [ai/project.json](../../project.json).

**You must read and follow [`task-workflow`](../task-workflow/SKILL.md)** for the 6-step process and logging rules. This file only adds the plans-specific parts.

A task is one plan, or one or more phases of that plan. The source of truth is `<plans-dir>/`: `README.md` (index + conventions), `_template.md` (skeleton), `<group>/NNN-kebab-name/NNN-kebab-name.md` (each plan, one folder per plan with its overview and diagrams).

## Checkout and local Git permissions

Follow [`../../rules/worktree.md`](../../rules/worktree.md) and the project worktree policy it points to (`worktreePolicy` in `ai/project.json`). Plan files, overviews, diagrams, logs, indexes and every other file under `<docs-dir>/` are edited directly on `main` and must be committed **and pushed to `origin/main`** in the same task under its standing authorization; do not ask again, do not create a worktree for these files, and never leave them only in a worktree branch. Check the actual checkout and diff, preserve unrelated changes, and record where the work happened plus the commit hash and push result. Implementation code, tests, scripts, runtime/deployment configuration and migrations still use a worktree; split mixed changes and land the documentation part on `main` first or alongside.

## Log directory

`<plan-tasks-dir>/<plan-id>/`, where `<plan-id>` is the plan file name without `.md` (for example `<plan-tasks-dir>/007-cost-tracking-and-budget/`).

- `<root>` = `<plan-tasks-dir>`
- Template: `<plan-tasks-dir>/_template/log.md` (same skeleton as `<jira-tasks-dir>/_template/log.md`)
- Tracking table: `<plan-tasks-dir>/README.md`

## Step 1 - Intake from the plan

Read `<plans-dir>/README.md` (conventions, index, plan-closing notes) and the assigned plan file. In the plan, read: status ("Trạng thái"), dependencies ("Phụ thuộc"), goal ("Mục tiêu"), scope ("Phạm vi", in/out), design ("Thiết kế"), phases (work, files/projects touched, verification, estimated complexity), definition of done ("Tiêu chí hoàn thành"), risks ("Rủi ro") and the change log ("Nhật ký thay đổi"). Also read the dependency plans and the plan's row in the index.

Log: the assigned phase/scope, DoD items ticked vs not, contradictions or missing information between the plan and the real code, dependency plans that are not yet `done`.

## Additions to the remaining steps

When plan editing is authorized, follow [plan-customer-overview](../plan-customer-overview/SKILL.md) to create a missing companion or synchronize the existing one whenever the plan is changed. This applies to implementation work that updates phases, DoD, status, dependencies, or verification evidence. Read-only research/review only reports a missing or stale overview; it does not authorize writing one. Keep the existing six task steps and diagram decisions unchanged.

| Step | Addition for plans |
|---|---|
| 2 Research code | Follow the phase's "files/projects touched" section; record differences between the plan and the real code. |
| 3 Proposal | Decide which phase to do; if the scope of an `approved` plan must change, agree the change here and note the intended entry for the plan's change log ("Nhật ký thay đổi"). |
| 5 Verification | Run exactly the command/behaviour in the phase's verification section. |
| 6 Handover | Check every DoD item of the plan against evidence; state what verification is still missing (real CLI, CI, DB...). If the plan changed, create/synchronize its customer overview, backlinks, and catalog entry in the same handover. |

## Diagrams (`<diagram-dir>/`)

Diagram handling lives in [references/diagrams.md](references/diagrams.md). Read it only when the plan has a "Diagram" section, diagrams already exist for the phase, or the user asks to draw one. Where a diagram exists it is the contract for implementation, and diagram and code change together.

## Plans-specific rules (from `<plans-dir>/README.md`)

- Changing the scope of a plan after it is `approved` must be recorded in the plan's change log ("Nhật ký thay đổi"); never edit silently.
- Do not tick a DoD checkbox that has not been verified; `done` is not proof of production acceptance - state the missing verification in the plan.
- Plan status values: `draft | approved | in-progress | done | abandoned`. Change the plan status and the index row only when the user asks or when the DoD is genuinely met, and record the reason in the change log.
- A plan says *what to do / when it is done*, it does not assign work to a specific AI (that belongs to `<director-dir>/`). For large tasks also use the `eng-director` skill to cut work packages, linked from `log.md`.
- Jira git conventions (the project's `git-conventions` skill, if any) do not apply to plans. For implementation worktrees, use the plan branch convention in the project worktree policy (`worktreePolicy` in `ai/project.json`); documentation work needs no branch or PR: it goes straight to `main` and is pushed under the standing rule. Do not ask again for its stage/commit/push permission; other Git operations require the relevant authorization. Record dependency plans and related plans in the "Thông tin task" (task info) section.
- Process docs (logs) live under `<plan-tasks-dir>/`; the plan files themselves live in `<plans-dir>/`.

## End of turn

Update the task's row in `<plan-tasks-dir>/README.md`. **Mandatory at handover (step 6):** stage the task's files, then delegate `python ai/tools/plan-groups.py --check` (and `--apply` if it reports a plan in the wrong group) to a background subagent without waiting for it (edit no more files in the plan folder after launching), as the user has standing-authorized for this script only (see [the shared rule](../../rules/plan-groups.md)). The subagent returns only the script's verbatim output; when its completion notice arrives you output that result without commentary and record it, plus any new plan path, in the log. Skipping this leaves the plan in the wrong folder. If the phase/DoD genuinely changed, update the plan file and its change log (and the `<plans-dir>/README.md` index when the status changes). If a diagram was added or changed, update `<diagram-dir>/README.md` too. After the last doc edit of the turn, commit and push the task's `<docs-dir>/` files to `main` as in `task-workflow` (record hash and push result in the log). The link in the chat reply is `<plan-tasks-dir>/<plan-id>/log.md`, plus the diagram file if one was created or changed.

Whenever the plan file was edited, create or refresh `<plans-dir>/<group>/<plan-id>/overview.md` before ending the turn, add the plan header backlink and `overviews/README.md` catalog entry, and link both documents in the handover. Preserve source status and explicitly separate intended capabilities from verified readiness; `done` is not production acceptance.
