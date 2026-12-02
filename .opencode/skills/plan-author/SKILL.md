---
name: plan-author
description: Write or update a feature implementation plan in <plans-dir>/ and its required customer-value overview using the standard templates. Use when a new feature is requested or a plan's scope must change. Mermaid diagrams remain optional at the user's choice.
---

<!-- Auto-synced from ai/skills/plan-author/SKILL.md by ai/tools/Sync-SkillRedirects.ps1. Edit the canonical file only. -->
# Plan Author

> Paths in angle brackets such as `<plans-dir>`, `<project>` and `<repo>` are project settings; resolve them from [ai/project.json](../../../ai/project.json).

Every new or edited plan must be accompanied by its customer-value overview in the same change. Read and follow [plan-customer-overview](../../../ai/skills/plan-customer-overview/SKILL.md); the detailed plan remains the implementation contract. No separate export request or confirmation is needed for this companion.

## Checkout and local Git permissions

Read [`../../rules/worktree.md`](../../../ai/rules/worktree.md) before editing, together with the project worktree policy it points to (`worktreePolicy` in `ai/project.json`). That policy's standing rule requires everything under `<docs-dir>/` (plans, overviews, diagrams, logs, indexes) to be edited directly on `main` and to be committed **and pushed to `origin/main`** in the same task, without a new permission question or a dedicated worktree. Follow that rule's checkout checks, push checks and preservation of unrelated changes. Implementation code still uses a worktree. Never leave a plan only in a worktree branch or unpushed.

Diagrams are optional at plan time and are the user's call. Once the plan file is written, **ask the user whether to draw the diagrams now**; never draw them (or skip them) without asking. Sometimes the plan comes first and the diagrams are drawn later (see the `plan-task` skill). When diagrams exist, implementation follows them (`plan-task`, step 4).

## Process
1. Read `<plans-dir>/README.md` and `<plans-dir>/_template.md`; read related plans to avoid duplication and to identify dependencies.
2. Survey the existing code layout (projects, layers, entry points) so the design follows the real structure. State which projects are touched.
3. Create `<plans-dir>/<group>/NNN-kebab-name/NNN-kebab-name.md` (one folder per plan) (NNN = next number, never reuse), fill every template section. `<group>` is `done-verified`, `done-unverified` or `not-done`; a new plan starts in `not-done`.
4. Each phase needs a **verification** that can be run and a **complexity 1-5** (scale in the `complexity-triage` skill).
5. The Definition of Done is a checklist of observable items; every risk has a mitigation.
6. Create or synchronize `<plans-dir>/<group>/NNN-kebab-name/overview.md` (same folder as the plan), using `plan-customer-overview`. Add the overview link to the plan header and its catalog row to `<plans-dir>/overviews/README.md`.
7. Update the index table in `<plans-dir>/README.md`. Check the plan/overview pair for consistent scope, prerequisites, status, and evidence before handover.
8. **Ask the user** whether to draw the diagrams now: workflow only, code-flow only, both, or later. If "later", set the plan's "Diagram" section to `Chưa vẽ (vẽ sau theo yêu cầu)`. If yes, draw them (see below) and link them from the plan's "Diagram" section. Synchronize the overview if this changes the customer-facing scope or evidence; diagram choice does not defer the overview.

## Diagrams (only when the user says yes)
Read `<diagram-dir>/README-mermaid-style.md` first and follow its dark-background colour standard.

| Where | What | When |
|---|---|---|
| `<plans-dir>/<group>/NNN-slug/diagram/NN-<slug>.md` | Business/runtime workflow: actors, components, states, data flow | For a plan that adds or changes a flow. Update the existing file if the workflow already has one; otherwise use the next free `NN` (never renumber). |
| `<plans-dir>/<group>/NNN-slug/diagram/code-flow/NN-<slug>.md` | Function-level path: entry point, classes, methods, calls, where state is written | For the phases that touch code. The target (to-be) trace names the classes/methods that will be created or changed. |

Rules:
- Draw the as-is flow from the real code first (for changed flows), then the to-be flow of the plan. Mark to-be parts as "design, unverified" until code exists.
- Separate what was read from code from what was inferred, as the existing diagrams do.
- Cover the happy path, the failure/retry/cancel paths, and the boundaries between projects.
- Each plan phase must say which diagram nodes/steps it implements, so a phase can be checked against the diagram.
- Add or update the rows in `<diagram-dir>/README.md` (and `<diagram-dir>/code-flow/README.md` for code-flow files), with the plan id in the "Plan" column.
- Link every diagram file from the plan file ("Diagram" section) and from the plan task's `log.md`.

## Related docs
When the change also needs documentation pages outside the plan itself (a docs index, a reference page, a runbook, a restructure of existing docs), follow the `docs-author` skill. Diagrams still follow `<diagram-dir>/README-mermaid-style.md`.

## Rules
- A plan says *what to do / when it is done*; it does not assign work to a specific AI (that belongs to the orchestration flow, `agent-orchestrator`).
- Changing an `approved` plan means adding a change-log ("Nhật ký thay đổi") entry with the reason, and updating the diagrams in the same change; never edit silently.
- Do not invent APIs or libraries: verify in the repo or put it under open questions.
- Emphasis in plan text follows "Nhấn mạnh trong plan" in `<plans-dir>/README.md` (same integrated-labels + signaling method as the diagrams): labelled callouts (`Quyết định`, `Chưa kiểm chứng`, `Cảnh báo`, `Câu hỏi mở`) placed next to the item they qualify, used sparingly, never colour or bold alone. Apply when creating or editing a plan; retrofit older plans only when touched.
- A phase that is too large (> ~10 files or > 2 projects) must be split so it can be handed to one worker as a single task.

## Output
A valid plan file and its customer-value overview (linked both ways), their index/catalog entries, the diagram files and their index rows if the user asked for them, and a summary of open questions that need a human decision. Link both plan and overview in the handover.
