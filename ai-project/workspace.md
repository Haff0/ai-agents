# Workspace profile (project-specific facts)

Everything that is true only for the projects wrapped by this workspace lives here or in `ai-project/` next to it. Entry files (`AGENTS.md`, `CLAUDE.md`, `.cursorrules`) and the shared setup in `ai/` must stay generic and point to this file instead of repeating these facts. Machine-readable settings are in `ai/project.json` (names, folders) and `ai-project/repos.json` (per-repo settings).

## Projects

Each project is its own Git repository checked out under `reposDir` (`src/<repo>`, see `ai/project.json`). The workspace root repo ignores `src/*`, so a project's history never mixes with the framework's history.

| Repo | Code root | Remote | Dev branch (UAT) |
|---|---|---|---|
| `Membership` | `src/Membership/BoApi` | Bitbucket `ecr-your-membership-api` | `dev` |
| `Ticketing` | `src/Ticketing/BoApi` | Bitbucket `ecr-your-stock` (shared remote, separate checkout) | `dev-generic-ticket` |
| `Stock` | `src/Stock/BoApi` | Bitbucket `ecr-your-stock` (shared remote, separate checkout) | `dev-generic-mobile` |

Ticketing and Stock share one remote, so they are told apart only by folder. Dev branches also live in `ai-project/repos.json` and in `documentation/lessons/LESSONS.md` (L-005).

## Other local folders

- `worktree/wt-<repo>/<slug>`: task checkouts (`worktreesDir`). The checkout rules are in `ai/rules/worktree.md`.
- `Test/` (`Test/PostmanTest/PostmanPlaywrightRunner` is its own Git repo), `Script/`, `Sql/`: local tooling, ignored by the workspace repo.

## Jira

- Task logs are `documentation/jira-tasks/jt-<repo>/<key>/log.md` (`jt-Membership`, `jt-Ticketing`, `jt-Stock`).
- Read Jira through the Atlassian connector; do not use `Script/get_jira_details.ps1`.
- Branch, commit and PR conventions: skill `git-conventions` (`ai-project/skills/git-conventions/SKILL.md`).

## Adding a project

1. Clone or create it as `src/<repo>` (its own Git repo).
2. Add `<repo>` to `repos` in `ai/project.json`.
3. Add an entry to `ai-project/repos.json` with its `devBranch`, and a row to the table above.
4. Add project-only skills to `ai-project/skills/` and run `ai/tools/Sync-SkillRedirects.ps1`.

## Project docs and routines

- `ai-project/docs/current-architecture.md`: architecture snapshot of the wrapped code (project-specific, unverified against the current checkout).
- `ai-project/routines/`: Jira-related routines (`cleanup-worktree-weekday`, `summarize-jira-tasks-to-docs`). Scheduled tasks keep pointing at `.claude/routines/<name>/SKILL.md`, which is a redirect stub to the real file here. `daily-lessons-distill` stays in `.claude/routines/` because it only touches lessons and works for any project.

## Project-specific rules (moved out of the entry files)

These apply only to the projects listed above; entry files such as `.cursorrules` point here instead of repeating them.

- Branch names for new work: `feature/{task-key}-Description` (feature) or `fixbug/{task-key}-Description` (bug fix). Before committing, check out the branch with that name.
- Never `git add`, commit or push: the `agent` folder, files related to `Antigravity`, `boapi.xml` and `appsettings.json`.
- Prelive branch names change over time: never assume one; ask the user which prelive branch to use.
- C# code follows the `csharp-coding-standards` skill (`ai-project/skills/csharp-coding-standards/SKILL.md`). Seat calculation: `Quantity * (PassengerType.Number ?? 1)`.
- Build-generated files that do not block removing a worktree: `?? .vscode/` and ` M BoApi/BoApi/BoApi.xml`.
- Test projects are created under `Test/<repo>/<Name>/`.
