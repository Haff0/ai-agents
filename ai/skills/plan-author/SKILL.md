---
name: plan-author
description: Write or update a feature implementation plan in documentation/plans/ using the standard template, together with the Mermaid diagrams (documentation/diagram/ and documentation/diagram/code-flow/) that the implementation must follow. Use when a new feature is requested or a plan's scope must change.
---

# Plan Author

Diagrams are optional at plan time and are the user's call. Once the plan file is written, **ask the user whether to draw the diagrams now**; never draw them (or skip them) without asking. Sometimes the plan comes first and the diagrams are drawn later (see the `plan-task` skill). When diagrams exist, implementation follows them (`plan-task`, step 4).

## Process
1. Read `documentation/plans/README.md` and `documentation/plans/_template.md`; read related plans to avoid duplication and to identify dependencies.
2. Survey the existing code of the repos the plan touches (`Membership`, `Ticketing`, `Stock`, each with its own layers) so the design follows the real structure. State which projects are touched.
3. Create `documentation/plans/NNN-kebab-name.md` (NNN = next number, never reuse), fill every template section.
4. Each phase needs a **verification** that can be run and a **complexity 1-5** (based on `director/model-registry.md`).
5. The Definition of Done is a checklist of observable items; every risk has a mitigation.
6. Update the index table in `documentation/plans/README.md`.
7. **Ask the user** whether to draw the diagrams now: workflow only, code-flow only, both, or later. If "later", set the plan's "Diagram" section to `Chưa vẽ (vẽ sau theo yêu cầu)`. If yes, draw them (see below) and link them from the plan's "Diagram" section.

## Diagrams (only when the user says yes)
Read `documentation/diagram/README-mermaid-style.md` first and follow its dark-background colour standard.

| Where | What | When |
|---|---|---|
| `documentation/diagram/NN-<slug>.md` | Business/runtime workflow: actors, components, states, data flow | For a plan that adds or changes a flow. Update the existing file if the workflow already has one; otherwise use the next free `NN` (never renumber). |
| `documentation/diagram/code-flow/NN-<slug>.md` | Function-level path: entry point, classes, methods, calls, where state is written | For the phases that touch code. The target (to-be) trace names the classes/methods that will be created or changed. |

Rules:
- Draw the as-is flow from the real code first (for changed flows), then the to-be flow of the plan. Mark to-be parts as "design, unverified" until code exists.
- Separate what was read from code from what was inferred, as the existing diagrams do.
- Cover the happy path, the failure/retry/cancel paths, and the boundaries between projects.
- Each plan phase must say which diagram nodes/steps it implements, so a phase can be checked against the diagram.
- Add or update the rows in `documentation/diagram/README.md` (and `documentation/diagram/code-flow/README.md` for code-flow files), with the plan id in the "Plan" column.
- Link every diagram file from the plan file ("Diagram" section) and from the plan task's `log.md`.

## Related docs
When the change also needs documentation pages outside the plan itself (a docs index, a reference page, a runbook, a restructure of existing docs), follow the `docs-author` skill. Diagrams still follow `documentation/diagram/README-mermaid-style.md`.

## Rules
- A plan says *what to do / when it is done*; it does not assign work to a specific AI (that belongs to `director/`).
- Changing an `approved` plan means adding a change-log ("Nhật ký thay đổi") entry with the reason, and updating the diagrams in the same change; never edit silently.
- Do not invent APIs or libraries: verify in the repo or put it under open questions.
- Emphasis in plan text follows "Nhấn mạnh trong plan" in `documentation/plans/README.md` (same integrated-labels + signaling method as the diagrams): labelled callouts (`Quyết định`, `Chưa kiểm chứng`, `Cảnh báo`, `Câu hỏi mở`) placed next to the item they qualify, used sparingly, never colour or bold alone. Apply when creating or editing a plan; retrofit older plans only when touched.
- A phase that is too large (> ~10 files or > 2 projects) must be split so the Director can cut work packages easily.

## Output
A valid plan file, the plan index row, the diagram files and their index rows if the user asked for them, and a summary of open questions that need a human decision.
