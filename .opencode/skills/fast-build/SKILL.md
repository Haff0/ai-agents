---
name: fast-build
description: Build and test Membership, Ticketing or Stock quickly. Do it in a worktree on a branch `fast-build-<task>` cut from the local base branch `local/fast-build` (all old EF migrations squashed into one empty Baseline per DbContext), not in the task worktree. This skill also owns the base branch `local/fast-build` itself. Adding a new EF migration is a different skill (`add-migration`). Applies only inside the ai-agents workspace and the repos listed in `ai/project.json` under `repos`; never use it for any other project. Use when a build or test is explicitly allowed for these repos, or when the user asks to create, refresh or use a fast-build worktree.
---

# Redirect

This skill is centralized at [../../../ai-project/skills/fast-build/SKILL.md](../../../ai-project/skills/fast-build/SKILL.md).

**Always read and follow the canonical file in `ai-project/skills/`.** This redirect exists for tool discovery compatibility.
