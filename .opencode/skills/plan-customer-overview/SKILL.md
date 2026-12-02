---
name: plan-customer-overview
description: Create or synchronize a concise Vietnamese customer-value overview alongside a feature plan in <plans-dir>/. Use whenever a plan is created or edited, or when the user requests a customer-facing comparison of selected plans. Explain capabilities, user flow, limits, and evidence without changing the implementation workflow.
---

<!-- Auto-synced from ai/skills/plan-customer-overview/SKILL.md by ai/tools/Sync-SkillRedirects.ps1. Edit the canonical file only. -->
# Plan Customer Overview

> Paths in angle brackets such as `<plans-dir>`, `<project>` and `<repo>` are project settings; resolve them from [ai/project.json](../../../ai/project.json).

Write for a customer deciding what a plan will enable and whether to examine it further. The implementation plan remains the source of truth for scope, phases, contracts, and completion criteria. This skill adds a companion document; it does not authorize implementation, tests, status transitions, or diagrams.

## Required documentation method

For every overview creation or edit, follow [docs-author](../../../ai/skills/docs-author/SKILL.md), including its repository-specific callout and diagram rules. Read sections 1–3 and 6 of its [AI Documentation Playbook](../../../ai/skills/docs-author/references/AI_DOCUMENTATION_PLAYBOOK.md) and the selected recipe. Use Progressive Disclosure (Recipe 2) as the normal main method for rapid customer review: answer first, customer outcome and main journey next, optional detail through source links. Choose another method only when the reader's task calls for it and record the reason; do not apply all recipes.

Before drafting, record the audience, 3–7 actual reader questions (mark inferred questions as assumptions), the chosen method, and a preservation inventory in the task log. Inventory customer-relevant prerequisites, inputs/results, failure paths, security/data boundaries, costs, exclusions, decisions and evidence gaps from the source; link detailed contracts rather than copying them. Mark absent or conflicting information instead of deleting it or inventing an answer. Use [references/playbook-checklist.md](../../../ai/skills/plan-customer-overview/references/playbook-checklist.md) to map this method to the companion output and record the review after writing. The template is a scaffold, not proof of compliance.

## Paired output

- Plan: `<plans-dir>/<group>/NNN-slug/NNN-slug.md`.
- Overview: `<plans-dir>/<group>/NNN-slug/overview.md`, in the same folder as the plan.
- Template: `<plans-dir>/overviews/_template.md`.
- Catalog: `<plans-dir>/overviews/README.md`. Each entry links to both files; do not duplicate status in this catalog.
- Add the overview link to the plan header. A new plan is not ready for handover until both documents and their catalog links exist.

## When to synchronize

Follow [the shared rule](../../../ai/rules/plan-customer-overview.md). Create the overview in the same change as every new plan. When an existing plan is edited, create its missing overview or refresh the existing one before handover. This includes plan work that changes scope, dependencies, phases, DoD, status, or recorded verification. Do not backfill unrelated plans unless requested.

Read-only analysis/review does not grant write permission. Report a missing or stale overview as a finding; do not create files during a read-only task. Once plan editing is authorized, the companion update is part of that edit and needs no separate confirmation.

## Writing workflow

1. Read the plan, its current index row, dependencies that affect customer use, and linked evidence relevant to claimed readiness. Use the current checkout, not a remembered status. Resolve contradictions if the sources establish an answer; otherwise say `Chưa xác minh` and name the conflict.
2. Fill the Vietnamese template in natural, connected prose. Open with 2–4 sentences answering what the customer gains and when to read the page, distinguishing future design from current availability. Put outcomes and the main journey before optional detail. The seven unnumbered questions are default coverage prompts: rename, reorder or combine them into 3–7 meaningful reader questions when appropriate, keeping all relevant coverage. Aim for roughly 150–250 words of explanatory content, excluding metadata and references; never remove context or material limits to meet this editorial target.
3. Describe up to three observable customer capabilities. Distinguish the change introduced by this plan from capabilities supplied by dependencies. For infrastructure plans, identify the operator or the indirect customer benefit without inventing a user interface.
4. Give one short, realistic user journey in complete sentences: who starts it, the required input/prerequisite, what happens, the observable result, and any material failure/stop condition. Keep enough context here to understand the journey without opening several files. Mark an illustrative scenario and assumptions as such. Make future capabilities clear with natural wording such as `Plan này dự kiến...`; use `Đã quan sát` only with evidence. Avoid class names, schemas and API details unless they change a customer's decision. Do not force a diagram: link an existing relevant diagram; creating/editing one still follows the user's diagram choice and the repository's Mermaid rules.
5. Keep prerequisites, exclusions, material costs, security/data boundaries and acceptance gaps visible next to the capability or step they qualify, never behind `<details>` or only in the footer. Use the labelled callouts defined in `<plans-dir>/README.md` when something must stand out: `Quyết định`, `Cảnh báo`, `Chưa kiểm chứng`, or `Câu hỏi mở`. Use them sparingly, one material point per callout. For `Chưa kiểm chứng`, distinguish `Đã kiểm:`, `Chưa kiểm:` and `Suy luận:` accurately; reading a plan is document inspection, not execution evidence. Include costs or estimates only when sourced; never invent ROI, confidence scores or priorities.
6. Copy the plan's actual status and separately explain the evidence: plan/design only, implementation/source inspected, recorded automated checks, or real-environment acceptance. These are evidence descriptions, not replacement status values or a mandatory linear progression. Link each readiness claim to its source, date, and scope. Historical results must say `Theo bằng chứng ...; chưa chạy lại`. `done` alone never establishes customer readiness.
7. Link material capability, limitation, readiness and decision claims to the supporting source near the claim. For a decision, preserve its actual status (proposed/accepted/unknown), the reason and recorded trade-off; distinguish an open choice from an accepted decision. Do not create an ADR or a rationale the source does not contain. Put the document owner (or `Chưa xác định`), update date, inspection scope and source revision in the footer; note relevant uncommitted inputs and do not imply that the commit contains them.
8. Update catalog/backlinks and review the source/overview pair against the preservation inventory and playbook section 6. Resolve each local link and anchor, compare old/new content for lost conditions and failures, and inspect any diagram source at the appropriate level. Walk through the three reader tasks in playbook step D: find the starting point, understand the main journey, and trace a decision's reason. Record each result as checked by document inspection, not applicable with a reason, or unverified with what is missing. Static checks do not prove rendering, live behavior, customer usability or speed; do not run build/test under this skill without the required authorization.

## Voice

Address the reader as `bạn` where helpful; name the actual operator when that is clearer. Prefer short paragraphs that connect the situation, action, and outcome. Use a list only when it improves comparison, not by default under every heading. Explain terms such as `cảnh báo nhiễu` in everyday language (`cảnh báo quá nhiều dù lệnh không có vấn đề`). Keep a neutral, conversational tone without sales promises, chat filler, or assurances unsupported by the plan. Preserve important distinctions in ordinary sentences: for example, `Plan hiện chưa bắt đầu, nên chưa có kết quả thực tế để đánh giá.` Raw Git/status metadata and the author's build/test activity belong in the references or task log unless needed for the customer's decision.

## Comparing several plans on request

Keep each companion current when writes are authorized. Additionally export one file under `<plan-overviews-dir>/YYYY-MM-DD-review.md` (use a descriptive suffix rather than overwriting an unrelated review). Start with a comparison table: plan, customer problem, expected capability, main condition/limit, evidence. Follow it with the selected customer cards and links to their companion files. Include only the requested plans. Do not rank them or invent estimates without an explicit basis. For a read-only request, show the comparison in chat unless file creation is separately authorized.

## Research and limits

Read [references/evidence.md](../../../ai/skills/plan-customer-overview/references/evidence.md) when explaining the method, changing the format, or making an effectiveness claim. It records empirical support for plain-language summaries, meaningful headings, and access to source detail. It does not establish a software-plan review speedup, an optimal word count, or the accuracy of AI-generated summaries. Do not repeat the research bibliography in every customer card.

## Handover

Report findings, the chosen method, files changed, preserved content and remaining assumptions/unverified checks, in that order. Link the plan, overview and logged playbook review. Do not claim build/test, visual rendering, usability or live acceptance from document generation. Keep existing task logging, approval, worktree and diagram rules in force. The overview, catalog and backlinks live under `<docs-dir>/`, so commit and push them to `main` with the plan change as `ai/rules/worktree.md` requires.

## Scripted scaffolding

`pwsh ai/tools/New-PlanOverview.ps1 -Plan <id> -Capability "<title>"` creates `overview.md` from the template, adds the plan-header backlink and the catalog row (idempotent, never overwrites). Write the prose yourself afterwards, then run `python ai/tools/Check-PlanIndex.py` and `pwsh ai/tools/Test-LogLinks.ps1 -Path <plan folder>` for the link and catalog checks.
