---
name: plan-task
description: Use when the user gives a plan number/name or phase from documentation/plans (such as 001-ai-cli-runner, 007-cost-tracking-and-budget) and asks to read, research, analyze, implement or review it. Contains only the plans-specific parts (intake from the plan file, plan conventions, log directory); the 6-step process and logging rules live in the `task-workflow` skill.
---

# Plan task - the task source is the `documentation/plans` folder

**You must read and follow [`task-workflow`](../task-workflow/SKILL.md)** for the 6-step process and logging rules. This file only adds the plans-specific parts.

A task is one plan, or one or more phases of that plan. The source of truth is `documentation/plans/`: `README.md` (index + conventions), `_template.md` (skeleton), `NNN-kebab-name.md` (each plan).

## Log directory

`documentation/plan-tasks/jt-<project>/<plan-id>/`, where `<project>` comes from `ai/project.json` (currently `Claude-Workspace`) and `<plan-id>` is the plan file name without `.md` (for example `documentation/plan-tasks/jt-Claude-Workspace/007-cost-tracking-and-budget/`).

- `<root>` = `documentation/plan-tasks`
- Template: `documentation/plan-tasks/_template/log.md` (same skeleton as `documentation/jira-tasks/_template/log.md`)
- Tracking table: `documentation/plan-tasks/README.md`

## Step 1 - Intake from the plan

Read `documentation/plans/README.md` (conventions, index, plan-closing notes) and the assigned plan file. In the plan, read: status ("Trạng thái"), dependencies ("Phụ thuộc"), goal ("Mục tiêu"), scope ("Phạm vi", in/out), design ("Thiết kế"), phases (work, files/projects touched, verification, estimated complexity), definition of done ("Tiêu chí hoàn thành"), risks ("Rủi ro") and the change log ("Nhật ký thay đổi"). Also read the dependency plans and the plan's row in the index.

Log: the assigned phase/scope, DoD items ticked vs not, contradictions or missing information between the plan and the real code, dependency plans that are not yet `done`.

## Additions to the remaining steps

| Step | Addition for plans |
|---|---|
| 2 Research code | Follow the phase's "files/projects touched" section; record differences between the plan and the real code. |
| 3 Proposal | Decide which phase to do; if the scope of an `approved` plan must change, agree the change here and note the intended entry for the plan's change log ("Nhật ký thay đổi"). |
| 5 Verification | Run exactly the command/behaviour in the phase's verification section. |
| 6 Handover | Check every DoD item of the plan against evidence; state what verification is still missing (real CLI, CI, DB...). |

## Diagrams (`documentation/diagram/`) for plans

A plan may have its diagrams drawn together with the plan or later; the user decides. Check the plan's "Diagram" section. If diagrams exist, implementation follows them. If they do not, **ask the user at step 3** whether to draw them before coding (workflow `documentation/diagram/`, code-flow `documentation/diagram/code-flow/`, both, or skip). If the user defers them, log "diagram deferred" and continue; the diagrams can be drawn after the code, from the real code, and then marked as read from code.

| Step | Diagram action |
|---|---|
| 2 Research code | Draw the current flow (as-is) of the phase's area if no diagram exists yet. Use `code-flow/` for function-level traces, `NN-*.md` for business/runtime workflows. |
| 3 Proposal | If the plan has diagrams, read them and use them as the target. If they are missing or stale, ask the user whether to draw/update the workflow (`documentation/diagram/NN-*.md`) and the function-level trace (`documentation/diagram/code-flow/NN-*.md`) before code. Mark drawn diagrams design/unverified until code exists. |
| 4 Code change | **If diagrams exist, follow them.** Implement the nodes/steps the phase maps to; class and method names, call order, and state writes must match the code-flow diagram. Before writing code that deviates, update the diagram (and the plan change log if scope changes), then log the deviation. |
| 5 Verification | Check each implemented diagram step against the code and the phase's verification result. |
| 6 Handover | Check that the workflow and code-flow diagrams match the final code (update line numbers/names). Mark any part not verified by a real run as unverified. |

Rules:

- Where a diagram exists it is the contract for implementation. Log in step 4 which diagram steps were implemented, or that diagrams were deferred by the user's decision.
- Where a diagram exists, diagram and code must change together; never leave a diagram that disagrees with merged code.
- Before drawing, read `documentation/diagram/README-mermaid-style.md` and follow its dark-background colour standard.
- Use the next free `NN` number for a new workflow file (`documentation/diagram/NN-<slug>.md`), or update the existing file if the workflow already has one. Never renumber existing files.
- Add or update the row in the table in `documentation/diagram/README.md`, with the plan id in the "Plan" column.
- Note in the diagram file which parts were read from code and which were inferred, the same way the existing diagrams do.
- Link the diagram file from the plan's `log.md` in the entry for the step where it was drawn. Do not create the diagram only in chat.

## Plans-specific rules (from `documentation/plans/README.md`)

- Changing the scope of a plan after it is `approved` must be recorded in the plan's change log ("Nhật ký thay đổi"); never edit silently.
- Do not tick a DoD checkbox that has not been verified; `done` is not proof of production acceptance - state the missing verification in the plan.
- Plan status values: `draft | approved | in-progress | done | abandoned`. Change the plan status and the index row only when the user asks or when the DoD is genuinely met, and record the reason in the change log.
- A plan says *what to do / when it is done*, it does not assign work to a specific AI (that belongs to `director/`). For large tasks also use the `eng-director` skill to cut work packages, linked from `log.md`.
- The Jira git conventions (`git-conventions`) do not apply to plans. There is no plan-specific branch/commit/PR convention yet: ask the user before creating a branch/commit (repo base branches are in `ai/rules/worktree.md`). Record dependency plans and related plans in the "Thông tin task" (task info) section.
- Process docs (logs) live under `documentation/plan-tasks/`; the plan files themselves live in `documentation/plans/`.

## End of turn

Update the task's row in `documentation/plan-tasks/README.md`. If the phase/DoD genuinely changed, update the plan file and its change log (and the `documentation/plans/README.md` index when the status changes). If a diagram was added or changed, update `documentation/diagram/README.md` too. The link in the chat reply is `documentation/plan-tasks/jt-<project>/<plan-id>/log.md`, plus the diagram file if one was created or changed.
