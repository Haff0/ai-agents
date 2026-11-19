# Docs layout of this workspace

Project-specific half of the `docs-author` skill (`ai/skills/docs-author/SKILL.md`). It is referenced by `docsLayout` in `ai/project.json`; the generic method lives in the skill and its playbook.

## Mapping to this repo
Paths are relative to the docs root, `documentation/` (formerly `docs/`). If the docs root moves again, update this table in the same change.

| Playbook concept | Where it lives here |
|---|---|
| Entry point / index by task | `README.md` at the docs root |
| Overview, "what does the system do" | `feature/README.md` |
| Flow page (workflow) | `diagram/NN-*.md` (business/runtime), `diagram/code-flow/NN-*.md` (function-level) |
| Reference (API, config, per-feature contract) | topic files at the docs root (`api-contract.md`, `sandbox.md`, ...), `openapi/v1.json` |
| How-to / runbook | `runbook/` |
| Tutorial / first run | `local-deployment/` |
| Decision record (ADR) | the plan's "Nhật ký thay đổi" section in `plans/`; create a separate decision folder only for a decision that belongs to no plan |
| Plans, per-task logs, lessons | `plans/`, `plan-tasks/`, `lessons/` (follow `plan-author` / `plan-task`; do not restructure) |

## Repo rules that override the generic playbook
- **Diagrams:** Mermaid source only, using the dark-background colour standard in `diagram/README-mermaid-style.md`. Add new diagrams to the index rows in `diagram/README.md` (and `diagram/code-flow/README.md`), with the plan id.
- **Integrated labels + signaling (playbook Recipe 6):** every Mermaid block anywhere in `documentation/` follows section 10 of `diagram/README-mermaid-style.md`: action/data labels on arrows between components, meaning never carried by colour alone, the main path emphasised by line width (not by a new colour, because Có/Không keep green/red), secondary paths dashed, and a `> **Đường:**` legend line under the diagram. Apply it to every diagram you create or edit; retrofit untouched diagrams only when asked. Reference example: `diagram/01-workrequest-lifecycle.md`.
- **Text that must stand out** follows the same method: a labelled callout next to the item it qualifies, rare, never colour or bold alone. For plans the exact callouts are in "Nhấn mạnh trong plan" in `plans/README.md` (reference example: `plans/009-web-dashboard.md`, sections 5 and 6); in other pages reuse the same callout labels.
- **Do not renumber** plans or diagrams, and do not move plan files: `CLAUDE.md`, skills and task logs reference those paths. Moving the docs root is a separate, user-requested change that must update all references (code, tests, scripts, skills, agent entry files); historical task logs and `lessons/corrections.log.md` keep their old paths.
- **Language:** documentation pages are Vietnamese like the existing docs; `SKILL.md` files are English.
- **Evidence marker:** when a fact cannot be traced, write `Chưa xác minh` (general rules are in the skill).
