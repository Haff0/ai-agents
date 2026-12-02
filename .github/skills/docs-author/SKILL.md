---
name: docs-author
description: Write, restructure or reorganize technical documentation (docs index, flow pages, runbooks, reference pages, ADR-style decisions) organized by reader questions instead of by file. Use when the user asks to write, rewrite, split, merge, move or improve docs, build a docs index/README, or review documentation quality. Follows the project's own docs layout when ai/project.json defines docsLayout.
---

<!-- Auto-synced from ai/skills/docs-author/SKILL.md by ai/tools/Sync-SkillRedirects.ps1. Edit the canonical file only. -->
# Docs Author

Organize documentation around **reader questions**: answer first, details later, one source of truth per technical contract, nothing lost in the rewrite.

The full method is in [references/AI_DOCUMENTATION_PLAYBOOK.md](../../../ai/skills/docs-author/references/AI_DOCUMENTATION_PLAYBOOK.md) (Vietnamese). Read sections 1-3 and 6 before starting; read the recipe (section 4) only for the method you picked. Section 7 (research sources) is background, not needed for the work.

## Process
1. **Survey** (playbook step A): list the existing files, the index/README, diagrams, plans and internal links. Name the readers and write down 3-7 real questions they need answered; mark any guessed question as an *assumption*.
2. **Inventory what must survive**: API contracts, constraints, failure paths, security conditions, config, ownership, trade-offs. Do not delete content that merely looks outdated without evidence; flag it instead.
3. **Pick one main method** from the table in playbook section 1 (at most two helpers). Do not apply every recipe.
4. **Write or restructure** (playbook step C). Keep mandatory warnings and required steps visible; never hide them in collapsible sections.
5. **Verify** (playbook step D and the checklist in section 6): every relative link and anchor resolves, diagram syntax renders, before/after comparison shows no lost content.


## Project layout
Where the docs live, which rules override the generic playbook and how playbook concepts map to this project is project-specific. Read `docsLayout` in [ai/project.json](../../../ai/project.json) (a file path; skip this step when the key is absent) and follow it before writing. Without it, use the playbook as is and ask the user where the docs root is.

## Git
Everything this skill writes under `<docs-dir>/` stays on `main` and is committed and pushed to `origin/main` in the same task, as `ai/rules/worktree.md` requires: never leave such files only in a worktree/branch, uncommitted or unpushed. Stage only the files you changed, never `git add -A`; report the commit hash and push result.

## Output
Report in this order: problems found -> method chosen -> files created or changed (with commit hash and push result) -> what was preserved unchanged -> what is unverified or assumed.
