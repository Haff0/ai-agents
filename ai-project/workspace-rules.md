# Workspace-specific rules for the wrapped projects

Rules that hold only for the projects in `workspace.md` (not for the shared kit in `ai/`). They moved here from `.cursorrules`, which now only points at the shared setup. Branch, commit and PR naming is defined by the `git-conventions` skill and C# style by the `csharp-coding-standards` skill; neither is repeated here.

## Git in the project repos (under `reposDir`)

- Before changing code or committing, check that the repo is on the branch the task needs (dev branch per repo: `workspace.md`, `repos.json`).
- Prelive: never assume the prelive branch name; it changes over time. Ask the user "Which prelive branch should I check?" before checking anything on prelive.
- When asked only to checkout and commit, do just that: do not re-run or re-validate the code changes first.
- `git add` must skip `agent`, files that belong to Antigravity, `boapi.xml` and `appsettings.json`. Never commit or push them.

## Scripts

- Prefer PowerShell for helper scripts. Read Jira through the Atlassian connector, not through a local fetch script (see `workspace.md`).

## Dropped when this file was split out of `.cursorrules`

- The `feature/{task}-Description` and `fixbug/{task}-Description` branch format: `git-conventions` defines the format now. Ask the user if the older format is still wanted.
- The C# naming, Allman braces and `async` rules and the seat formula: they live in `csharp-coding-standards`.
