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

## Why Entities alone is enough (and what it is not enough for)

- The model, the DbContexts, the migrations and the `ModelSnapshot` all live in `BoApi/Entities`. That project references only `BoApi/Common` and `BoApi/Infrastructure` (which references `Common`). So the worktree needs exactly these three folders. `Services`, `Repositories`, `DTOs` and `BoApi/BoApi` are not needed to compute a migration.
- What Entities cannot do alone is create a DbContext for the EF tools. In the app that is done by `AddDbContext` in `BoApi/BoApi`; Entities has no `IDesignTimeDbContextFactory`, and several contexts have no constructor that takes only `options` (`LogDbContext` in Ticketing and Membership; `TransactionDbContext` and `TicketingTransactionDbContext` in Ticketing, which also take `IConfiguration`). So a small local design-time project is added next to Entities (step 5). It is never committed.
- Status: run end to end on 2026-11-25 with a throwaway entity change (one new nullable string property, then everything discarded):
  - `Membership` `CustomerDbContext` (.NET Core 3.1, EF 5.0.2): `migrations add` 41 s, clean cherry-pick.
  - `Ticketing` `LogDbContext` (no options-only constructor, factory passes `null` for `UserResolverService`): 10 s, clean cherry-pick.
  - `Stock` `CustomerDbContext` (net10.0, EF 10.0.12, tool 8.0.2 only prints a warning): 14 s, snapshot conflict on cherry-pick, solved as in step 9.
  - `Start-AddMigration.ps1` and `Finish-AddMigration.ps1` (added 2026-12-01) automate the same steps. The parts that read the source (DbContext constructors, baseline folder and namespace, `Entities.csproj` facts, the generated design-time project) were tested on a fixture tree; the git flow (sparse worktree, merges, cherry-pick, removal) and the compile of the generated project have not been run on a real repo yet, so check the first run's JSON.
  - Not verified: the contexts whose constructor needs `IConfiguration` (`Ticketing` `TransactionDbContext` and `TicketingTransactionDbContext`). If one fails inside the design-time project, or step 6 fails for a reason that cannot be fixed there, use the fallback at the end.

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

Then do step 11 (log). If a context cannot be handled (no constructor that takes `DbContextOptions`, no `*_Baseline`, an unreadable EF version) the script says so before changing anything it cannot undo; do that part by hand with the steps below.

## Steps by hand (only if the scripts cannot be used)

1. **Update the base.** `pwsh ai-project/tools/Start-FastBuild.ps1 -Repo <Repo> -BaseOnly` (recreates the base worktree if needed, hiding it from VS Code first; `fetch origin`; merges `origin/<devBranch>` into `local/fast-build`; it does not create a fast-build task worktree).
2. **Create the worktree.** First hide it from VS Code Source Control (it must happen before the folder exists): `pwsh ai-project/tools/Sync-VsCodeIgnoredRepos.ps1 -Add worktree/wt-<Repo>/migration-<task-kebab>`. Then `pwsh ai/tools/New-TaskWorktree.ps1 -Repo <Repo> -Slug migration-<task-kebab> -Branch migration-<task> -Base local/fast-build -NoPull`, then set the push block above. If the branch exists but the folder is gone: `git -C <git-root> worktree add <path> migration-<task>` and `git -C <path> merge --no-edit local/fast-build`.
3. **Keep only Entities on disk.** `git -C <wt> sparse-checkout set BoApi/Entities BoApi/Common BoApi/Infrastructure`. Cone mode keeps the root files and the files directly in `BoApi/` (`Directory.Build.props`, `nuget.config`, and so on). Check that only these folders exist under `BoApi/`. If a build error shows that Entities needs another folder, add it with `git sparse-checkout add`.
4. **Bring the model change in.** `git -C <wt> merge --no-edit <task-branch>`. The model changes must be committed on the task branch; if they are not, ask the user before committing. Resolve conflicts keeping both sides' intent; stop and tell the user if a conflict is outside the three folders.
5. **Add the local design-time project** (untracked, never `git add` it): `BoApi/MigrationDesign/MigrationDesign.csproj` plus one source file.
   - `OutputType` `Exe`; `TargetFramework` equal to the one in `Entities.csproj`; `PackageReference` `Microsoft.EntityFrameworkCore.Design` at the same version as `Microsoft.EntityFrameworkCore.SqlServer` in `Entities.csproj` (`PrivateAssets` `all`); `ProjectReference` to `..\Entities\Entities.csproj`.
   - One `IDesignTimeDbContextFactory<T>` per DbContext whose model changed, plus an empty `Main`. Use the namespace that the DbContext file declares.
     ```csharp
     public static class Program { public static void Main() { } }

     public class ApiDbContextFactory : IDesignTimeDbContextFactory<ApiDbContext>
     {
         public ApiDbContext CreateDbContext(string[] args)
         {
             var options = new DbContextOptionsBuilder<ApiDbContext>()
                 .UseSqlServer("Server=.;Database=design-time-only;Trusted_Connection=True")
                 .Options;
             return new ApiDbContext(options); // or (options, null, new ConfigurationBuilder().Build()) for contexts that need the extra arguments
         }
     }
     ```
   - The connection string is a dummy: `migrations add` never connects. If a constructor reads a setting from `IConfiguration`, supply it with `AddInMemoryCollection`. Pass `null` for `UserResolverService`.
6. **Add the migration** for every DbContext whose model changed: `dotnet ef migrations add <Name> --context <Ctx> --project BoApi/Entities/Entities.csproj --startup-project BoApi/MigrationDesign/MigrationDesign.csproj --output-dir <the folder of that context's baseline> --namespace <its namespace>`. Take the folder and namespace from the context's existing `*_Baseline` files. Check `dotnet ef --version` first: a tool older than the repo's EF Core only warns; do not update global tools without permission.
7. **Check the result** with `git -C <wt> status --short`: only `<Name>.cs`, `<Name>.Designer.cs` and the changed `ModelSnapshot` of each context may be new or modified (plus the untracked `MigrationDesign` folder). Anything else means the model change was not what the user intended: stop and report.
8. **Commit only those files** by explicit path (never `git add -A`), one-line message, no attribution.
9. **Pick it into the task worktree:** `git -C <task-worktree> cherry-pick <commit>`. A `ModelSnapshot` conflict is expected for `Stock` `CustomerDb` (the repo copy was written by an older EF, so the file is reformatted as a whole). Resolve it by taking the migration commit's snapshot: `git -C <task-worktree> checkout --theirs -- <snapshot>`, `git add` it, then `GIT_EDITOR=true git cherry-pick --continue`. Never keep the task branch's snapshot: it lacks the new model lines, and the next migration would add the column again. This is only correct when the task branch has not moved since step 4; any other conflicting file means someone else changed the model: stop and report.
10. **Remove the worktree.** First delete the `BoApi/MigrationDesign` folder you created, then follow "Gỡ worktree sạch" in `ai/rules/worktree.md`: `git -C <git-root> worktree remove <wt>` (no `--force` except for the ignored files that rule allows). These repos use the reftable ref format, and on Windows git can delete the folder but then print `failed to delete '.git/worktrees/<name>': Invalid argument`. If the folder is gone, run `git -C <git-root> worktree prune -n` to check that only this entry is listed, then `git -C <git-root> worktree prune`. Then run `pwsh ai-project/tools/Sync-VsCodeIgnoredRepos.ps1`. Keep the branch `migration-<task>` until the task branch is pushed.
11. **Log** the commands, the commit and the cherry-pick result in the task log.

## Clean up when the task branch is pushed

When the user allows the push of the task branch and it succeeds, delete `migration-<task>` in the same turn with `pwsh ai-project/tools/Stop-FastBuild.ps1 -Repo <Repo> -Task <task> -TaskBranch <task-branch>`. It removes `migration-<task>` and the task's `fast-build-<task>` together, after checking that `git cherry <task-branch> migration-<task> local/fast-build` prints no `+` line (the third argument keeps the baseline commits out of the result). Do not touch `local/fast-build`.

## Fallback

If the design-time project cannot be made to work, create the worktree without sparse checkout (skip step 3 and 5) and use `--startup-project BoApi/BoApi/BoApi.csproj`. This is the route used when the baseline was created, so it is known to work, but it compiles the whole solution.

## Limits

- Never touch any database: no `database update`, no scripts against a DB.
- Migration branches are not release or pipeline branches.
