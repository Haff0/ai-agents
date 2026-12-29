# Workspace profile (project-specific facts)

Everything that is true only for the projects wrapped by this workspace lives here or in `ai-project/` next to it. Entry files (`AGENTS.md`, `CLAUDE.md`, `.cursorrules`) and the shared setup in `ai/` must stay generic and point to this file instead of repeating these facts. Machine-readable settings are in `ai/project.json` (names, folders) and `ai-project/repos.json` (per-repo settings).

## Projects

Each project is its own Git repository checked out under `reposDir` (`src/<repo>`, see `ai/project.json`). The workspace root repo ignores `src/*`, so a project's history never mixes with the framework's history.

The list of projects, their code roots, remotes and dev branches (UAT) is in `ai-project/repos.json` (one entry per repo: `codeRoot`, `remote`, `devBranch`). Read it from there; do not copy it into other files.

Ticketing and Stock share one remote, so they are told apart only by folder. Dev branches also live in `ai-project/repos.json` and in `documentation/lessons/LESSONS.md` (L-005).

## Other local folders

- `worktree/wt-<repo>/<slug>`: task checkouts (`worktreesDir`). The checkout rules are in `ai/rules/worktree.md`.
- `tests/` (the only test folder; `tests/PostmanTest/PostmanPlaywrightRunner` and `tests/PostmanTest/postman` are their own Git repos), `Script/`, `Sql/`: local tooling, ignored by the workspace repo (`tests/` keeps only its `.gitkeep`).

## Jira

- Task logs are `documentation/jira-tasks/jt-<repo>/<key>/log.md` (`jt-Membership`, `jt-Ticketing`, `jt-Stock`, `jt-Partner`, `jt-ecr-tms-api`, `jt-Haff-Window`).
- Read Jira through the Atlassian connector; do not use `Script/get_jira_details.ps1`.
- Branch, commit and PR conventions: skill `git-conventions` (`ai-project/skills/git-conventions/SKILL.md`).

## Haff-Window

How to log a task (no Jira ticket needed), build and test commands and known pitfalls: `ai-project/rules/haff-window.md`. Read it before changing code there.

## Adding a project

1. Clone or create it as `src/<repo>` (its own Git repo).
2. Add `<repo>` to `repos` in `ai/project.json`.
3. Add an entry to `ai-project/repos.json` with its `devBranch`, `codeRoot` and `remote`.
4. Add project-only skills to `ai-project/skills/` and run `ai/tools/Sync-SkillRedirects.ps1`.

## Project docs and routines

- `ai-project/docs/current-architecture.md`: architecture snapshot of the wrapped code (project-specific, unverified against the current checkout).
- `ai-project/workspace-rules.md`: rules that hold only for the wrapped projects (git habits in the project repos, prelive, files never to commit).
- `ai-project/routines/`: Jira-related routines (`cleanup-worktree-weekday`, `summarize-jira-tasks-to-docs`). Scheduled tasks keep pointing at `.claude/routines/<name>/SKILL.md`, which is a redirect stub to the real file here. `daily-lessons-distill` stays in `.claude/routines/` because it only touches lessons and works for any project.

## Project-specific rules (moved out of the entry files)

These apply only to the projects listed above; entry files such as `.cursorrules` point here instead of repeating them.

- Branch names follow the `git-conventions` skill. Before committing, check out the task branch.
- Never `git add`, commit or push: the `agent` folder, files related to `Antigravity`, `boapi.xml` and `appsettings.json`.
- Prelive branch names change over time: never assume one; ask the user which prelive branch to use.
- C# code follows the `csharp-coding-standards` skill (`ai-project/skills/csharp-coding-standards/SKILL.md`). Seat calculation: `Quantity * (PassengerType.Number ?? 1)`.
- Build-generated files that do not block removing a worktree: `?? .vscode/` and ` M BoApi/BoApi/BoApi.xml`.
- Test projects are created under `tests/<repo>/<Name>/` (lowercase `tests`, `<repo>` lowercase: `membership`, `ticketing`, `stock`); never in a `Test/` folder or inside a project repo or worktree. Layout, format and naming: `ai-project/rules/test-project.md` (read it before writing, changing or reviewing tests).
