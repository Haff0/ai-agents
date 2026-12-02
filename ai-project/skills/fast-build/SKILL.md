---
name: fast-build
description: Build and test Membership, Ticketing or Stock quickly. Do it in a worktree on a branch `fast-build-<task>` cut from the local base branch `local/fast-build` (all old EF migrations squashed into one empty Baseline per DbContext), not in the task worktree. This skill also owns the base branch `local/fast-build` itself. Adding a new EF migration is a different skill (`add-migration`). Applies only inside the ai-agents workspace and the repos listed in `ai/project.json` under `repos`; never use it for any other project. Use whenever a build or test of these repos is needed, or when the user asks to create, refresh or use a fast-build worktree.
---

# Fast build worktree

## Scope

- Only the ai-agents workspace and the repos in `ai/project.json` `repos` (`Membership`, `Ticketing`, `Stock`). Any other project does not use this skill.
- Every build or test of these repos runs in the `fast-build-<task>` worktree. Do not build in the task worktree, in the base worktree or in the main checkout. The one exception is refreshing the base's build cache (see "Build cache").
- New EF migrations are not made here: use the `add-migration` skill (Entities-only branch `migration-<task>`).
- Whether a build or test may run is decided only by `ai/rules/build-test.md` (section "Ngoại lệ"): inside a `fast-build-<task>` worktree it is allowed in advance, so run it after changing code as the verification step of the task. Its scope and limits are stated there only. This skill says where and how to run.

## Why

These repos carry hundreds to thousands of EF migration Designer files (about 500 MB of C# in `Stock`). A clean build compiles all of them (`Stock` 17 to 49 minutes). In the fast-build worktree they are squashed into one empty `Baseline` migration per DbContext, so a build takes seconds to a few minutes.

## Two layers of branches

| Layer | Branch | Worktree | Life |
|---|---|---|---|
| Base | `local/fast-build` | `worktree\wt-<Repo>\fast-build` | Long-lived. The baseline commit plus merges of the repo's dev branch (`ai-project/repos.json`). No task work, never built for a task. Holds the build cache (its git-ignored `bin/` and `obj/`). `add-migration` also cuts its branch from here. |
| Task | `fast-build-<task>` | `worktree\wt-<Repo>\fast-build-<task>` | Created when the task first needs a build. Kept between consecutive builds of the same task so the incremental build stays fast. Removed, together with its branch, at the moment the task branch is pushed (see "Clean up when the task branch is pushed"). |

`<task>` is the Jira key or a short kebab-case name of the work: `fast-build-YS-12559`, `fast-build-plan-079`.

Rules for both layers:

- Local only, no upstream, push blocked: `git config branch.<branch>.pushRemote no-push-local-branch`. Never push them and never merge them into a real branch.
- Baseline id is `<yyyyMMdd>000000_Baseline`, dated about one month before it was made, so it sorts after every old migration of that DbContext. `Up()` and `Down()` are empty; the Designer and `ModelSnapshot` hold the full model.
- Never cherry-pick the baseline commit. A local DB that already has the old migrations just records the empty baseline on the first `Migrate()`; migrations dated after the baseline that the DB does not have yet are applied normally. That is intended, so do not ask the user about it.
- Hidden from VS Code Source Control. **Before** creating or recreating a worktree of either layer, run `pwsh ai-project/tools/Sync-VsCodeIgnoredRepos.ps1 -Add worktree/wt-<Repo>/<folder>` from the workspace root (VS Code does not close a repository it has already opened). After removing one, run it with no arguments. The folder name must be `fast-build` or `fast-build-<task-kebab>`.

## Prepare the task worktree (before a build)

One command does all of it:

```
pwsh -NoProfile -File ai-project/tools/Start-FastBuild.ps1 -Repo <Repo> -Task <task> -TaskBranch <task-branch> [-TaskWorktree <path>] [-NoSyncWorkingTree]
```

It finds the workspace root itself (also from a root-repo worktree; pass `-Root` only when run from somewhere else), never builds, never pushes, and prints one JSON object (`path` is the worktree to build in, `cache` the cache status, `merged`, `syncedFiles`, `conflicts`, `warnings`, `next`). In order it:

1. Recreates the base worktree `worktree\wt-<Repo>\fast-build` from `local/fast-build` if the folder is gone, registering it with `Sync-VsCodeIgnoredRepos.ps1` first (the weekly worktree cleanup removes clean worktrees but keeps the branches). It does not rebuild the baseline while the branch exists.
2. Updates the base: `fetch origin`, merge `origin/<devBranch>`. A conflict aborts that merge and stops. `-SkipBaseUpdate` skips this step (offline).
3. Creates or reuses the task worktree for branch `fast-build-<task>` (if reused, any previously overlaid working-tree files are restored first; a new folder is registered with `Sync-VsCodeIgnoredRepos.ps1`, see "Rules for both layers"; the branch keeps the case of the task, `fast-build-YT-2559`; a new folder is the lower-case slug, `fast-build-yt-2559`; an existing worktree of that branch is found by branch, not by folder name), blocks pushing it, and copies the build cache into a new one.
4. Merges `local/fast-build`, then `-TaskBranch` (branches are shared by all worktrees of the repo, no push needed).
5. Unless `-NoSyncWorkingTree` is passed, automatically overlays any uncommitted changes (modified, added, renamed, deleted) from `-TaskWorktree` (or the worktree checked out on `-TaskBranch`) into `fast-build-<task>`, saving backups in its gitdir. You do **not** need a local commit on the task branch or `git apply` just to run fast-build verification; the next `Start-FastBuild.ps1` or `Stop-FastBuild.ps1` restores those overlaid files cleanly before checking status.

It stops with an error when the base or the fast-build worktree has unrelated uncommitted changes (leave changes you did not make alone) and with exit code 2 when a merge into the task worktree conflicts: the merge stays in progress, resolve it there keeping both sides' intent, commit it, then build.

By hand (only if the script cannot be used): the same steps with `git -C <path> ...` (register the folder with `Sync-VsCodeIgnoredRepos.ps1 -Add` first, then `worktree add --no-track -b fast-build-<task> <path> local/fast-build`, `config branch.fast-build-<task>.pushRemote no-push-local-branch`, `Copy-BuildCache.ps1`, `merge --no-edit local/fast-build`, `merge --no-edit <task-branch>`). To keep a stranger's uncommitted file out of a merge, stash only that path with `git stash push -m "<unique-tag>" -- <path>`, merge, then `git stash apply <sha>` and drop that entry.

Run the script from the main workspace checkout (`<ws>\ai-project\tools\...`, absolute path), not from a root-repo worktree: the git gateway takes the workspace root from the location of its own copy, so from a worktree it does not recognise the repos under `src/` and denies `git config branch.<name>.pushRemote`.

## Migrations in the build

The workspace `Directory.Build.props` and `Directory.Build.targets` keep every migration out of the `Entities` compile except the `*ModelSnapshot.cs` files, so that a build does not compile hundreds of MB of Designer files (about 240 MB in `Ticketing`, 500 MB in `Stock`). The app also calls `Database.Migrate()` at start-up, so do not switch the exclusion off for the checkouts that hold the app. Because of it, a plain build never compiles a migration, even one added after the baseline.

In a fast-build worktree the old migrations are gone, so `ai-project/tools/fast-build-migrations.targets` (passed as `-p:CustomAfterMicrosoftCommonTargets`) adds the remaining `Migrations\**\*.cs` to the compile, except `*.Designer.cs` and the snapshots. It adds a few KB of source; a Designer file is about 1.3 MB in `Stock`. Do not turn `ImportDirectoryBuildProps` or `ImportDirectoryBuildTargets` off: the workspace files stay in force.

Never pass that file in the task worktree or the main checkout: there it would compile every old migration. A Designer file with an error is not caught by this build.

## Build cache (`bin/` and `obj/`)

A new worktree has no `bin/` or `obj/`, so its first build restores and compiles everything. The base worktree keeps them from its last build; copying them into a new task worktree makes that first build incremental.

- Measured on 2026-11-25 with `dotnet build -c Debug BoApi/BoApi/BoApi.csproj` right after a base build (compiler server warm), baseline-squashed branches:

  | Repo | Base build (refresh) | New worktree, no cache | New worktree, cache copied (copy time) | No-change build |
  |---|---|---|---|---|
  | Membership | 65 s | 81 s | 28 s | 18 s |
  | Ticketing | 38 s | 24 s | 19 s (2 s) | 5 s |
  | Stock | 40 s | 24 s | 20 s (4 s) | 7 s |

  So the cache saves little on `Ticketing` and `Stock` (about 5 s, minus the copy) because the squash already removed the big cost; it matters more on `Membership`. A fully cold machine (no warm compiler server, empty NuGet cache) was not measured.
- `Copy-BuildCache.ps1` keeps the timestamps on purpose: the new worktree's sources are newer than the copied outputs, so MSBuild never treats a stale output as current. Never "touch" the copied files.
- Do not commit `bin/` or `obj/` into `local/fast-build`. It is as fast (27 s measured) but each build then leaves about 130 tracked files modified, so no fast-build worktree is ever clean (cleanup, `status` checks and `worktree remove` all break), and every refresh adds hundreds of MB to the repo.
- Keep the cache fresh. The script prints whether the base HEAD is the commit the cache was built at. When it says stale or no marker, first build the base once in the base worktree: `dotnet build -c Debug BoApi/BoApi/BoApi.csproj -p:CustomAfterMicrosoftCommonTargets=<ws>\ai-project\tools\fast-build-migrations.targets` (same entry project in all three repos), then `pwsh ai-project/tools/Copy-BuildCache.ps1 -From <base-worktree> -Mark`, then copy. A stale cache is still correct (changed projects just rebuild), only slower.
- If the base worktree is recreated, its cache is gone: the first build refreshes it.

## Build or test

1. Prepare the task worktree (including the build cache): `Start-FastBuild.ps1`.
2. Run the build or test in the background, inside `<fast-build-task>` only. Use the PowerShell or Bash tool with `run_in_background: true`, give the project by absolute path (no `cd` needed) and write all output to a log file in the job's temp folder (`$CLAUDE_JOB_DIR/tmp`; outside a background job, the session scratchpad):
   ```
   dotnet build -c Debug <fast-build-task>\BoApi\BoApi\BoApi.csproj -p:CustomAfterMicrosoftCommonTargets=<ws>\ai-project\tools\fast-build-migrations.targets *> <log> ; "exit=$LASTEXITCODE" | Add-Content <log>
   ```
   Tests the same way: `dotnet test <test-project> -p:CustomAfterMicrosoftCommonTargets=<same file> *> <log>` (no `--no-build`, so the changed code is compiled).
   The extra property makes the build compile the migrations added after the baseline (see "Migrations in the build"). Keep it on every build of the worktree, including the cache refresh: switching it on and off makes `Entities` and everything after it rebuild. Do not poll and do not sleep: keep working on other parts of the task, or end the turn if nothing else is left. The harness reports when the command ends; only then read the tail of the log (the `exit=` line, `error` lines, `Build succeeded`, test totals) instead of the whole file. Start the build and the test of one worktree one after the other, never at the same time (they share `obj/`).
3. Log the exact command and the real result in the task log (`task-workflow` step 5), and say that it ran on the squashed baseline: it proves the code compiles and the tests pass without the old migrations, not that the old migrations are valid. Migrations added after the baseline are compiled, but only their `Up`/`Down` file, not the `*.Designer.cs` file.
   The base branch has a commit "Do not generate the XML documentation file in fast build" that removes `<DocumentationFile>BoApi.xml</DocumentationFile>` from `BoApi/BoApi/BoApi.csproj`. Without it, a Debug build rewrites the tracked `BoApi/BoApi/BoApi.xml` in `Ticketing` and `Stock` and the worktree is never clean. With it, a clean worktree stays clean after a build; if a build still changes a tracked file, leave it and tell the user.
4. Keep the worktree for the next build of the same task so the incremental build stays fast, until the task branch is pushed (next section). Do not remove it earlier just because a build finished.

## Clean up when the task branch is pushed

Whenever the task branch of one of these repos is pushed (only when the user allowed the push; never push without permission), remove that task's fast-build worktree and branch in the same turn, right after the push succeeds. Pushing is the signal; do not try to detect it later. Do the same for the task's `migration-<task>` branch (see `add-migration`).

```
pwsh -NoProfile -File ai-project/tools/Stop-FastBuild.ps1 -Repo <Repo> -Task <task> -TaskBranch <task-branch>
```

It handles `fast-build-<task>` and the task's `migration-<task>` (skill `add-migration`) together. It restores any working-tree overlay created by `Start-FastBuild.ps1`, checks everything first, and removes nothing if a check fails:

- the worktree is clean (discard build-only leftovers there, never in the task worktree);
- no commit exists only on that branch. The check is `git cherry <task-branch> <branch> local/fast-build`: the third argument is required, without it every baseline commit of `local/fast-build` shows up as `+`. A `+` line is a commit that is not on the task branch: tell the user before removing it;
- a `migration-<task>` worktree that still exists is reported, not removed (finish `add-migration` step 10 first).

Then it runs `git worktree remove` (no `--force`; when Windows deletes the folder but leaves the registration behind it runs `git worktree prune` after checking that only this worktree is stale), refreshes the VS Code ignore list (`Sync-VsCodeIgnoredRepos.ps1`) and `git branch -D` (local only and never merged, so `-d` refuses). It never touches `local/fast-build` or its worktree.

Log the cleanup in the task log. If the same task needs another build later, start again from "Prepare the task worktree".

## Create or recreate the base

Do this only when `local/fast-build` does not exist yet, or the user asks to move the baseline date. Details of the first run are in `documentation/plan-tasks/jt-Claude-Workspace/079-bitbucket-deploy-pipeline-improvement/log.md`.

1. Pick the base commit: `git -C <git-root> log --first-parent -1 --before="<date>" --format=%H origin/<devBranch>`. Fetch first. Do not `pull` the main checkout: it may hold the user's uncommitted edits.
2. Register the folder with VS Code ("Rules for both layers"), then `git -C <git-root> worktree add --no-track -b local/fast-build <ws>\worktree\wt-<Repo>\fast-build <commit>`, then `git config branch.local/fast-build.pushRemote no-push-local-branch`. Check `rev-parse --show-toplevel`, `branch --show-current`, `status --short`, `remote -v`, and that `git push --dry-run` fails.
3. Delete only EF migration code: `git ls-files -z 'BoApi/Entities/Migrations/*.cs' | xargs -0 rm` inside the worktree (snapshots included). Keep non-EF files: `Stock` `Migrations/ArchiveDb/*.sql` are embedded resources run by a separate mechanism, and `BoApi/Resources/sql_init_*.sql` are read by migrations.
4. For each DbContext (list them from the `[DbContext(typeof(...))]` of the old snapshots; the output folder is the snapshot's folder):
   - `dotnet ef migrations add Baseline --context <Ctx> --project BoApi/Entities/Entities.csproj --startup-project BoApi/BoApi/BoApi.csproj --output-dir Migrations[/<Sub>] --namespace Entities.Migrations[.<Sub>]` (dotnet-ef 8.0.2 worked on the .NET Core 3.1 projects when the baseline was first made; check `dotnet ef --version` and use the installed tool).
   - `python ai-project/tools/Set-EfBaseline.py BoApi/Entities <Sub> <yyyyMMdd>000000` to fix the id, move the snapshot and empty `Up()`/`Down()`.
   - Check the new id is greater than the last old migration of that DbContext.
5. In the same worktree remove the line `<DocumentationFile>BoApi.xml</DocumentationFile>` from `BoApi/BoApi/BoApi.csproj` (Debug `PropertyGroup`) and commit it on its own with the message "Do not generate the XML documentation file in fast build" (one line, no attribution). Check with `dotnet msbuild BoApi/BoApi/BoApi.csproj -getProperty:DocumentationFile -p:Configuration=Debug`, which only evaluates and prints an empty value.
6. Compare snapshots with `git status`: an untouched snapshot means identical to the repo's. Commit with the message "Squash EF migrations into a local baseline for fast build" (one line, no attribution), then merge dev into the base and refresh the build cache ("Build cache").

Known DbContexts: `Stock` `ApiDbContext` (root), `CustomerDbContext` (`CustomerDb`), `TransactionDbContext` (`TransactionDb`); `Ticketing` `ApiDbContext` (root), `LogDbContext`, `TicketingCustomerDbContext`, `TicketingDbContext`, `TicketingTransactionDbContext`, `TransactionDbContext`; `Membership` `CustomerDbContext` (`CustomerDb`), `LogDbContext` (`LogDb`). Re-check the list when creating, it can change.

## Hotfix and prelive branches

`local/fast-build` tracks each repo's `devBranch` (`dev`, `dev-generic-ticket`, `dev-generic-mobile`). A `hotfix/`, `prelive/`, or `release/` branch often targets an older baseline or a different `TargetFramework` (for example `netcoreapp3.1` while `devBranch` is `net10.0`).

1. **Never guess `local/fast-build` state.** Always check the real values via the git gateway first:
   - `git show local/fast-build:BoApi/BoApi/BoApi.csproj` (check `<TargetFramework>`)
   - `git rev-list --left-right --count local/fast-build...<task-branch>`
2. **Do not merge a diverged hotfix/prelive branch into `local/fast-build`** (`Start-FastBuild.ps1` refuses `hotfix/`, `prelive/`, `release/` branches and mismatched `TargetFramework` by default).
3. **Do not run raw `dotnet build` directly in the task worktree** (`ai/hooks/build-guard-hook.ps1` blocks it). Report the checked `TargetFramework` and divergence to the user first; once the user explicitly approves building on the hotfix task worktree, run:
   ```
   pwsh -NoProfile -File ai-project/tools/Invoke-HotfixBuild.ps1 -Worktree <task-worktree> -Reason "<checked TFM and divergence>"
   ```
   The wrapper refuses non-hotfix branches, prints the verified `TargetFramework` and divergence, and passes `/p:GenerateDocumentationFile=false` so `BoApi.xml` stays clean (while workspace root `Directory.Build.props` still excludes old `Migrations\**\*.cs`).

## Limits

- Never touch any database: no `database update`, no scripts against a DB. The user handles DB changes. When the app may be run, including against UAT, is set by `ai/rules/build-test.md`.
- Fast-build branches are not release or pipeline branches: CI and deploy always use the real branches.
- Do not run the app from a fast-build worktree: `ServiceCollectionExtensions.cs` calls `IncludeXmlComments` on `BoApi.xml`, which fast build no longer generates (`Membership` has no tracked copy, `Ticketing` and `Stock` keep the old tracked one). Run the app from the task worktree.
