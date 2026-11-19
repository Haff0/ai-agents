---
name: docs-author
description: Write, restructure or reorganize technical documentation (docs index, flow pages, runbooks, reference pages, ADR-style decisions) organized by reader questions instead of by file. Use when the user asks to write, rewrite, split, merge, move or improve docs, build a docs index/README, or review documentation quality. Maps the generic playbook onto this repo's existing docs layout.
---

# Docs Author

Organize documentation around **reader questions**: answer first, details later, one source of truth per technical contract, nothing lost in the rewrite.

The full method is in [references/AI_DOCUMENTATION_PLAYBOOK.md](references/AI_DOCUMENTATION_PLAYBOOK.md) (Vietnamese). Read sections 1-3 and 6 before starting; read the recipe (section 4) only for the method you picked. Section 7 (research sources) is background, not needed for the work.

## Process
1. **Survey** (playbook step A): list the existing files, the index/README, diagrams, plans and internal links. Name the readers and write down 3-7 real questions they need answered; mark any guessed question as an *assumption*.
2. **Inventory what must survive**: API contracts, constraints, failure paths, security conditions, config, ownership, trade-offs. Do not delete content that merely looks outdated without evidence; flag it instead.
3. **Pick one main method** from the table in playbook section 1 (at most two helpers). Do not apply every recipe.
4. **Write or restructure** (playbook step C). Keep mandatory warnings and required steps visible; never hide them in collapsible sections.
5. **Verify** (playbook step D and the checklist in section 6): every relative link and anchor resolves, diagram syntax renders, before/after comparison shows no lost content.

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
- **Evidence:** do not invent architecture, benchmarks or service relationships. State facts only when traceable to code, config, a plan or a test; otherwise write `Chưa xác minh`.
- **Technical contracts** (API, config) keep a single source; other pages link to it instead of copying.
- Do not use subagents unless the user asks (see `AGENTS.md`).

## Output
Report in this order: problems found -> method chosen -> files created or changed -> what was preserved unchanged -> what is unverified or assumed.
