---
name: knowledge-capture
description: Queue what was learned in this thread into the two knowledge tiers (project facts under <docs-dir>/<repo>/knowledge/, reusable general knowledge under <knowledge-dir>/) with ai/tools/Add-Knowledge.ps1, without asking the user. Use at task handover (task-workflow step 6), when a thread established a non-obvious fact that is not in the INDEX yet, or when the user types /knowledge-capture. Vietnamese triggers - ghi nhớ kiến thức, lưu kiến thức, học từ thread này.
---

<!-- Auto-synced from ai/skills/knowledge-capture/SKILL.md by ai/tools/Sync-SkillRedirects.ps1. Edit the canonical file only. -->
# Knowledge capture

Goal: every thread leaves behind the reusable facts it established, so later sessions start smarter. The whole loop is automatic: capture here, then the daily routine `daily-knowledge-distill` verifies, merges, writes cards, regenerates the INDEX and publishes. **Never ask the user to approve a capture**; the user only reviews the changelog afterwards. Design: plan 084 (`<docs-dir>/ai-plans/084-knowledge-tiers.md`).

`<knowledge-dir>` and `<docs-dir>` are `paths.knowledgeDir` and `paths.docsDir` of `ai/project.json`.

## What qualifies

Queue a fact only when all hold:
- **New:** not already in `<knowledge-dir>/INDEX.md` or `<docs-dir>/<repo>/knowledge/INDEX.md` (grep the INDEX, do not read whole folders).
- **Verified or clearly marked:** seen in code, real output or an official doc in this thread. A hypothesis is queued only with `Evidence` saying `unverified`.
- **Reusable:** it would save a future session real research time or prevent a mistake. Skip task status, one-off values, things obvious from a file name.
- **Not an agent-behaviour rule:** a mistake the user corrected goes to lessons (`AGENTS.md`, "Học từ chỉnh sửa"), not here. User preferences go to the AI's own memory.

Usually 0 to 5 facts per thread. Zero is a fine answer.

## Choose the tier

Remove every project-specific name (repo, table, class, customer, endpoint). If the sentence is still true and useful, it is **general**; otherwise **project**.

| Tier | Command | Evidence |
|---|---|---|
| project | `-Tier project -Repo <Repo>` (`overview` for cross-repo facts) | Workspace-relative path in backticks, for example `` `<repos-dir>/<Repo>/path/File.cs:120` ``, a commit or a ticket key |
| general | `-Tier general` | Official doc link or a reproducible experiment; neutral example names (`Order`, `Customer`) |

A project fact that teaches a general lesson may be queued twice: the concrete fact as project, the neutral lesson as general.

## Command

```
pwsh -NoProfile -File ai/tools/Add-Knowledge.ps1 -Tier <general|project> [-Repo <Repo>] -Topic <kebab-topic> `
  -Fact "<1-3 sentences, verifiable>" -When "<situation or keywords that should recall it>" `
  -Evidence "<paths in backticks / links / unverified>" -Source "<task key, plan id or 'thread'>"
```

- Topic is a short kebab-case area (`ef-core`, `git`, `payments`, `renewal`, `database`). Reuse a topic that already exists in the INDEX.
- Each field is one line, Vietnamese for prose like the docs, English for code names.
- The script refuses secrets, e-mail addresses and, for the general tier, any project name or `<repos-dir>/` path. On refusal, fix the wording or switch the tier; never bypass it.
- Report the queued ids in one line (`Kiến thức đã ghi: KI-...`), or nothing when nothing qualified. Do not commit; the routine publishes.
