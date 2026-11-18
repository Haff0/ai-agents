# Diagrams (`<diagram-dir>/`) for plans

Diagram files live in the plan's own folder: `<plans-dir>/<group>/NNN-slug/diagram/` (workflow) and `<plans-dir>/<group>/NNN-slug/diagram/code-flow/` (function-level). `<diagram-dir>/` holds only the shared index (`README.md`, `code-flow/README.md`), the Mermaid style standard and cross-cutting diagrams. A diagram serving several plans lives in the folder of the first plan; the others link to it.

> Paths in angle brackets such as `<plans-dir>`, `<project>` and `<repo>` are project settings; resolve them from [ai/project.json](../../../project.json).

Read this only when the plan has a "Diagram" section, diagrams exist for the phase, or the user asks to draw or update one.

A plan may have its diagrams drawn together with the plan or later; the user decides. Check the plan's "Diagram" section. If diagrams exist, implementation follows them. If they do not, **ask the user at step 3** whether to draw them before coding (workflow `<diagram-dir>/`, code-flow `<diagram-dir>/code-flow/`, both, or skip). If the user defers them, log "diagram deferred" and continue; the diagrams can be drawn after the code, from the real code, and then marked as read from code.

| Step | Diagram action |
|---|---|
| 2 Research code | Draw the current flow (as-is) of the phase's area if no diagram exists yet. Use `code-flow/` for function-level traces, `NN-*.md` for business/runtime workflows. |
| 3 Proposal | If the plan has diagrams, read them and use them as the target. If they are missing or stale, ask the user whether to draw/update the workflow (`<plans-dir>/<group>/NNN-slug/diagram/NN-*.md`) and the function-level trace (`<plans-dir>/<group>/NNN-slug/diagram/code-flow/NN-*.md`) before code. Mark drawn diagrams design/unverified until code exists. |
| 4 Code change | **If diagrams exist, follow them.** Implement the nodes/steps the phase maps to; class and method names, call order, and state writes must match the code-flow diagram. Before writing code that deviates, update the diagram (and the plan change log if scope changes), then log the deviation. |
| 5 Verification | Check each implemented diagram step against the code and the phase's verification result. |
| 6 Handover | Check that the workflow and code-flow diagrams match the final code (update line numbers/names). Mark any part not verified by a real run as unverified. |

Rules:

- Where a diagram exists it is the contract for implementation. Log in step 4 which diagram steps were implemented, or that diagrams were deferred by the user's decision.
- Where a diagram exists, diagram and code must change together; never leave a diagram that disagrees with merged code.
- Before drawing, read `<diagram-dir>/README-mermaid-style.md` and follow its dark-background colour standard.
- Use the next free `NN` number for a new workflow file (`<plans-dir>/<group>/NNN-slug/diagram/NN-<slug>.md`), or update the existing file if the workflow already has one. Never renumber existing files.
- Add or update the row in the table in `<diagram-dir>/README.md`, with the plan id in the "Plan" column.
- Note in the diagram file which parts were read from code and which were inferred, the same way the existing diagrams do.
- Link the diagram file from the plan's `log.md` in the entry for the step where it was drawn. Do not create the diagram only in chat.
