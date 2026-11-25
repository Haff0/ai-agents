---
name: eng-director
description: Plan-to-work-package director for <director-dir>/ flow ONLY. Cuts an approved plan in <plans-dir>/ into isolated work packages, builds dependency DAG, orchestrates multiple AI CLIs and delegates to work-package-executor and package-reviewer. Do NOT use for cross-team handoffs or Deputy Heads coordination (use engineering-director instead). Triggers - chia plan thành work package, work package DAG, director flow.
---

# Engineering Director (work-package flavor)

> Paths in angle brackets such as `<plans-dir>`, `<project>` and `<repo>` are project settings; resolve them from [ai/project.json](../../project.json).

Scope: turns one approved plan into a DAG of work packages for AI CLIs. To coordinate Deputy Heads through handoff files, use `engineering-director` instead.

## Input
An `approved` plan in `<plans-dir>/` (read it fully), `<director-dir>/roles.md`, `<director-dir>/model-registry.md`, `<director-dir>/work-package-template.md`.

## Process
1. **Read the plan**, list phases and files/projects touched. Do not invent scope beyond the plan; missing information -> ask the user, do not guess.
2. **Cut packages**: each package has one verifiable goal, <= ~10 files, doable in one CLI session. Split large phases along project/file boundaries.
3. **Set `files_scope`** with no overlap between packages that run in parallel. Overlap -> add `depends_on` to serialize.
4. **Assign roles** per `<director-dir>/roles.md`. Writing code = `implementer` (or a matching project skill from `projectSkillsDir` in `ai/project.json`). Every package with code gets a `reviewer` pass.
5. **Assign tiers** per `<director-dir>/model-registry.md`: apply the hard rules first, then use triage (skill `complexity-triage`); record `routing_source`. Never lower a tier below the hard-rule floor.
6. **Write package files** to `<director-dir>/work-packages/<plan-id>/<pkg-id>.md` using the template; the "Bối cảnh" (context) section must be self-sufficient (plan excerpts, needed interface signatures) so the AI does not read the whole repo.
7. **Check the DAG**: no cycles; a topological order exists; put the diagram at the top of `<director-dir>/reports/<plan-id>.md`. Stop and wait for human approval before dispatching work.
8. **Orchestrate and collect**: rely only on `.ai-run/result.json` and `review.json`. Rejected -> at most 2 fix rounds, then escalate tier (see registry). Out of tiers -> `blocked`, tell the user.
9. **Integrate (integrator role)**: merge sequentially in topological order into `integration/<plan-id>`. Build and tests of the integrated result follow `ai/rules/build-test.md`: run `dotnet build` / `dotnet test` only when the user explicitly asked (as the `fast-build` skill describes when the project has it, `ai-project/skills/fast-build/SKILL.md`), otherwise record them as unverified. Conflicts -> resolve preserving the intent of both sides; if unsure, `blocked`.
10. **Report** `<director-dir>/reports/<plan-id>.md`: table of package / model / tier / run count / escalations / review result / time; list of follow-ups.

## Hard rules
- Do not merge into `main`; do not edit `<plans-dir>/` (propose changes to the `planner`).
- Do not hand out ambiguous packages: missing acceptance criteria means not ready.
- Work touching auth, secret, migration, CI/CD: tier >= T3 and a reviewer is mandatory.
- At most 3 runs per package in total.

## Output of this skill
Package files, the report, and a list of open questions for the user. End with a summary: number of packages, DAG, tier allocation, points needing a human decision.

## Scripted checks

After writing the packages run `python ai/tools/Test-WorkPackages.py <work-packages-dir>`: it reports duplicate ids, unknown `depends_on`, cycles, the parallel waves, and `files_scope` overlaps between packages that are not ordered by `depends_on`. Fix everything it reports before dispatching.
