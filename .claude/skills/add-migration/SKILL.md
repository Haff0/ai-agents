---
name: add-migration
description: Add a new EF Core migration for Membership, Ticketing or Stock in a short-lived worktree on a branch `migration-<task>` that contains only the Entities project (plus the Common and Infrastructure projects it references), cut from the local base branch `local/fast-build`. Commit the migration, cherry-pick it into the task worktree, then remove the worktree. Applies only inside the ai-agents workspace and the repos listed in `ai/project.json` under `repos`; never use it for any other project. Use when a task changes an entity or the model of one of these repos and needs a new migration.
---

# Redirect

This skill is centralized at [../../../ai-project/skills/add-migration/SKILL.md](../../../ai-project/skills/add-migration/SKILL.md).

**Always read and follow the canonical file in `ai-project/skills/`.** This redirect exists for tool discovery compatibility.
