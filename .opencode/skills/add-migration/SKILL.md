---
name: add-migration
description: Add a new EF Core migration for Membership, Ticketing or Stock in a short-lived worktree on a branch `migration-<task>` that contains only the Entities project (plus the Common and Infrastructure projects it references), cut from the local base branch `local/fast-build`. Commit the migration, cherry-pick it into the task worktree, then remove the worktree. Applies only inside the ai-agents workspace and the repos listed in `ai/project.json` under `repos`; never use it for any other project. Use when a task changes an entity or the model of one of these repos and needs a new migration.
---

<!-- Auto-synced from ai-project/skills/add-migration/SKILL.md by ai/tools/Sync-SkillRedirects.ps1. Edit the canonical file only. -->
# Add an EF migration (Entities-only worktree)

## Scope

- Only the ai-agents workspace and the repos in `ai/project.json` `repos` (`Membership`, `Ticketing`, `Stock`).
- New migrations are created only through this skill, never in the task worktree and never in the main checkout. Builds and tests of the task are a different job: see the `fast-build` skill.
- A user request to add a migration is permission for the build that `dotnet ef migrations add` runs itself. Any other build or test follows `ai/rules/build-test.md`.

## Status

- Only `Entities`, `Common` and `Infrastructure` are checked out; a small untracked design-time project creates the DbContexts for the EF tools. Why, the measured runs and the manual steps: [`references/manual-steps.md`](../../../ai-project/skills/add-migration/references/manual-steps.md).
- The scripts' git flow (sparse worktree, merges, cherry-pick, removal) has not been run on a real repo yet: check the first run's JSON.
- Not verified: contexts whose constructor needs `IConfiguration` (`Ticketing` `TransactionDbContext`, `TicketingTransactionDbContext`). If one fails, use the fallback in the reference file.

## Branch and worktree

| Item | Value |
|---|---|
| Branch | `migration-<task>`, cut from `local/fast-build` (the squashed baseline, so the snapshot is small and current). `<task>` is the Jira key or a short kebab-case name, for example `migration-YS-12559`. |
| Worktree | `worktree\wt-<Repo>\migration-<task>`, limited to the Entities project with sparse checkout. |
| Life | Short. Created when the task needs a migration, removed right after the migration is cherry-picked into the task worktree. The branch is deleted when the task branch is pushed. |
| Safety | Local only, push blocked: `git config branch.migration-<task>.pushRemote no-push-local-branch`. Never push or merge it. Never cherry-pick the baseline commit. |

## Two commands

The model change must be committed on the task branch first (if it is not, ask the user before committing). Then, from the workspace root (the scripts find it themselves, also from a root-repo worktree; pass `-Root` only when run from somewhere else):

```
pwsh ai-project/tools/Start-AddMigration.ps1 -Repo <Repo> -Task <task> -TaskBranch <task-branch> -Context <DbContext>[,<DbContext>...] -Name <MigrationName>
pwsh ai-project/tools/Finish-AddMigration.ps1 -Repo <Repo> -Task <task> -TaskBranch <task-branch> -Name <MigrationName> -Message '<one-line commit message>'
```

`Start-AddMigration.ps1` does steps 1 to 6 below and prints one JSON object (`path`, `merged`, `commands`, `runs` with the exit code, log file and log tail of each `dotnet ef` call, `next`):

- Updates the base through `Start-FastBuild.ps1 -BaseOnly` (`-SkipBaseUpdate` skips it, for offline use).
- Creates or reuses the worktree, keeps only the three folders on disk, merges `local/fast-build` and `-TaskBranch`.
- Writes the untracked `BoApi/MigrationDesign` project from the source of each `-Context`: target framework and EF Core version from `Entities.csproj`, one factory per context built from its constructor (`DbContextOptions` becomes the dummy-connection options, `IConfiguration` an empty stand-in that `-Setting Key=Value` can fill, any other parameter `default(T)`).
- Runs `dotnet ef migrations add <Name>` for each context, with the output folder and namespace taken from that context's `*_Baseline` migration. Without `-Name` it only prints the commands. It needs `dotnet-ef` installed; it never installs it.
- It stops with an error when the base or the migration worktree has uncommitted changes (the untracked `MigrationDesign` folder does not count), with exit code 2 when a merge conflicts (resolve it in the worktree, only inside the three folders; outside them stop and tell the user) and with exit code 3 when `dotnet ef` fails (nothing is committed; read the log and fix the cause).

`Finish-AddMigration.ps1` does steps 7 to 10:

- Checks `git status`: only `<timestamp>_<Name>.cs`, its `.Designer.cs` and a changed `*ModelSnapshot.cs` may be new or modified. Anything else stops it before committing.
- Commits those files by explicit path. The message lands on the task branch, so it must follow `git-conventions` (the script checks it against `ai-project/git-policy.json` unless the task branch is `plan/*`); one line, no attribution.
- Cherry-picks into the worktree that has the task branch checked out. A `ModelSnapshot` conflict is resolved with the migration commit's file only when the task branch has not moved since `Start-AddMigration.ps1` merged it; any other conflict, or a moved task branch, leaves the cherry-pick in progress and stops with exit code 2: tell the user.
- Deletes `BoApi/MigrationDesign`, removes the worktree (pruning a stale registration only after checking that this is the only one) and refreshes the VS Code ignore list. The branch `migration-<task>` stays.

Then log the commands, the commit and the cherry-pick result in the task log. If a context cannot be handled (no constructor that takes `DbContextOptions`, no `*_Baseline`, an unreadable EF version) the script says so before changing anything it cannot undo; do that part by hand with [`references/manual-steps.md`](../../../ai-project/skills/add-migration/references/manual-steps.md), which also has the fallback that builds the whole solution.

## Clean up when the task branch is pushed

When the user allows the push of the task branch and it succeeds, delete `migration-<task>` in the same turn with `pwsh ai-project/tools/Stop-FastBuild.ps1 -Repo <Repo> -Task <task> -TaskBranch <task-branch>`. It removes `migration-<task>` and the task's `fast-build-<task>` together, after checking that `git cherry <task-branch> migration-<task> local/fast-build` prints no `+` line (the third argument keeps the baseline commits out of the result). Do not touch `local/fast-build`.

## Limits

- Never touch any database: no `database update`, no scripts against a DB.
- Migration branches are not release or pipeline branches.
