## Mapping to this repo
Paths are relative to the docs root, `documentation/` (formerly `docs/`). If the docs root moves again, update this table in the same change.

| Playbook concept | Where it lives here |
|---|---|
| Entry point / index by task | `README.md` at the docs root |
| Overview, "what does the system do" | `overview/README.md` |
| Flow page (workflow) | `plans/<group>/NNN-slug/diagram/NN-*.md` (business/runtime), `plans/<group>/NNN-slug/diagram/code-flow/NN-*.md` (function-level); shared index and style in `plans/diagram/` |
| Reference (API, config, per-feature contract) | `api/api-contract.md`, `api/openapi/v1.json`, and per-feature topic files grouped by reader question in `ai-execution/`, `security/`, `operations/`, `integrations/`, `architecture/` |
| How-to / runbook | `operations/runbook/` |
| Tutorial / first run | `getting-started/` |
| Decision record (ADR) | the plan's "Nhật ký thay đổi" section in `plans/`; create a separate decision folder only for a decision that belongs to no plan |
| Plans, per-task logs, lessons | `plans/<group>/NNN-slug/` (plan + overview + diagrams together; group = `done-verified` | `done-unverified` | `not-done`, moved by `ai/tools/plan-groups.py`), `plan-tasks/`, `lessons/` (follow `plan-author` / `plan-task`) |

## Folder tree (by reader question)
`overview/` what the system is · `getting-started/` run it locally · `architecture/` (database, tenancy) how it works · `api/` contract and OpenAPI · `ai-execution/` how AI work is routed, budgeted and repaired · `security/` isolation, approval, guardrails · `integrations/` Git/PR, chat, notifications, issue trackers · `operations/` deploy, backup, retention, `runbook/` · `testing/` regression and live-acceptance notes · `plans/` (three status groups, each holding one folder per plan: `NNN-slug/NNN-slug.md`, `overview.md`, `diagram/`; plus shared `diagram/` index and `overviews/` catalog), `plan-tasks/`, `lessons/`, `temp/` process folders (not product docs). New topic pages go in the folder that answers the reader's question and get one line in `documentation/README.md` plus the folder's own `README.md`.

## Repo rules that override the generic playbook
- **Diagrams:** Mermaid source only, using the dark-background colour standard in `plans/diagram/README-mermaid-style.md`. Add new diagrams to the index rows in `plans/diagram/README.md` (and `plans/diagram/code-flow/README.md`), with the plan id.
- **Integrated labels + signaling (playbook Recipe 6):** every Mermaid block anywhere in `documentation/` follows section 10 of `plans/diagram/README-mermaid-style.md`: action/data labels on arrows between components, meaning never carried by colour alone, the main path emphasised by line width (not by a new colour, because Có/Không keep green/red), secondary paths dashed, and a `> **Đường:**` legend line under the diagram. Apply it to every diagram you create or edit; retrofit untouched diagrams only when asked. Reference example: `plans/diagram/01-workrequest-lifecycle.md`.
- **Text that must stand out** follows the same method: a labelled callout next to the item it qualifies, rare, never colour or bold alone. For plans the exact callouts are in "Nhấn mạnh trong plan" in `plans/README.md` (reference example: `plans/009-web-dashboard.md`, sections 5 and 6); in other pages reuse the same callout labels.
- **Do not renumber** plans or diagrams. Plan paths are `plans/<group>/NNN-slug/NNN-slug.md` and change when the status group changes; the Hrm `PlanSource` also still accepts the older flat `plans/NNN-slug.md`. Historical task logs keep the old flat paths. Moving the docs root is a separate, user-requested change that must update all references (code, tests, scripts, skills, agent entry files); historical task logs and `lessons/corrections.log.md` keep their old paths.
- **Language:** documentation pages are Vietnamese like the existing docs; `SKILL.md` files are English.
- **Evidence:** do not invent architecture, benchmarks or service relationships. State facts only when traceable to code, config, a plan or a test; otherwise write `Chưa xác minh`.
- **Technical contracts** (API, config) keep a single source; other pages link to it instead of copying.
- Do not use subagents unless the user asks (see `AGENTS.md`); the one standing exception is the `plan-groups.py` run at plan handover.
