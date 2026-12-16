# Skills

> Paths in angle brackets such as `<plans-dir>`, `<project>` and `<repo>` are project settings; resolve them from [ai/project.json](../project.json).

Each skill is a folder `<name>/SKILL.md` (frontmatter `name`, `description`), written in English. This folder is the only place with skill content; `.claude/skills`, `.agents/skills`, `.github/skills` and `.opencode/skills` hold redirect files only (same frontmatter, link to the canonical file). When you add a skill or change a description, update all four redirect folders.

## Which skill when

| Skill | Use when |
|-------|----------|
| `task-workflow` | Shared 6-step process and logging; reached through `jira-task` or `plan-task`, never used directly |
| `jira-task` | The user gives a Jira key/link |
| `plan-task` | The user gives a plan number/name or phase from `<plans-dir>/` |
| `plan-author` | Write or update a plan |
| `plan-customer-overview` | Create or sync the customer overview that goes with a plan |
| `docs-author` | Write or restructure technical documentation |
| `read-aloud` | The user asks for speech (opt-in only) |
| `tutor` | The user wants to learn, understand or explore a topic, or review earlier learning (personal tutor flow; text mode by default, opt-in spoken voice mode; state under `<learning-dir>/`) |
| `complexity-triage` | Rate task complexity and propose a tier (JSON only; plan 002) |
| `engineering-director` | Coordinate Deputy Heads through handoff files under `<handoff-dir>/` |
| `backend-workstream-executor` | Execute the Backend brief of an `engineering-director` handoff |
| `agent-orchestrator` | The user asked to run a task or plan with other AI agents or named accounts: choose writers and reviewers by role, write briefs, run workers, check the diff, log each delegated call (plan 078) |

Two flows exist side by side. The handoff flow (`engineering-director` -> `backend-workstream-executor`) works on goal directories with briefs and result files; nobody is spawned. The orchestration flow (`agent-orchestrator`) runs workers and reviewers in other AI CLIs and only starts when the user asks. Do not mix them in one task. The earlier work-package flow (`eng-director`, `work-package-executor`, `package-reviewer`) was retired: its contract files were specific to another project and are no longer in this repo. When to use agents or other AIs at all: `ai/rules/agent-usage.md`.

## Shared skills versus project skills

Everything in `ai/skills/` is meant to work in any project: it names no repo, product or machine path. What differs per project (docs folders, project name, repo list) lives in [ai/project.json](../project.json), and the skills refer to it through tokens such as `<plans-dir>`. A skill that only makes sense for one project goes in the folder named by `projectSkillsDir` in that file (here `ai-project/skills/`), together with project-only material such as `ai-project/docs-layout.md`. After adding or moving a skill, run `ai/tools/Sync-SkillRedirects.ps1` so every tool finds it.

Project skills live in that folder; list it to see them (here: Jira git conventions, the review-only workflow `pr-review` (code changes judged against project knowledge and code setup), C# coding standards, the CLI runner, the Postman item runner).

## Rules that apply to every skill

- `ai/rules/build-test.md`: the only place that says when a build or test may run; a skill step that mentions them follows it.
- `ai/rules/worktree.md`: choose the checkout before editing files. Anything a skill creates or edits under `<docs-dir>/` is always written on `main` and committed and pushed to `origin/main` in the same task; only code, tests, scripts, runtime config and migrations use a worktree.
