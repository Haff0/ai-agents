# Fast build — architecture, cache & base maintenance

Reference for maintaining `local/fast-build`, build cache, manual fallback and EF migration compile rules. Normal task builds only need [../SKILL.md](../SKILL.md).

## Why

`Membership`, `Ticketing` and `Stock` carry hundreds to thousands of EF migration Designer files (about 240 MB in `Ticketing`, 500 MB in `Stock`). A clean build compiles all of them (`Stock` 17 to 49 minutes). In the fast-build worktree they are squashed into one empty `Baseline` migration per DbContext, so a build takes seconds to a few minutes.

## Two layers of branches

| Layer | Branch | Worktree | Life |
|---|---|---|---|
| Base | `local/fast-build` | `worktree\wt-<Repo>\fast-build` | Long-lived. Baseline commit plus merges of `origin/<devBranch>`. Holds build cache (`bin/` and `obj/`). `add-migration` also cuts from here. |
| Task | `fast-build-<task>` | `worktree\wt-<Repo>\fast-build-<task>` | Created on first task build, reused for incremental builds, removed with its branch right after the task branch is pushed. |

Rules for both layers:

- Local only, no upstream, push blocked (`git config branch.<branch>.pushRemote no-push-local-branch`). Never push or merge them into a real branch.
- Baseline id is `<yyyyMMdd>000000_Baseline`, dated about one month before creation so it sorts after every old migration. `Up()` and `Down()` are empty; Designer and `ModelSnapshot` hold the full model. Never cherry-pick the baseline commit.
- Hidden from VS Code Source Control: **before** creating or recreating a worktree, run `pwsh -NoProfile -File ai-project/tools/Sync-VsCodeIgnoredRepos.ps1 -Add worktree/wt-<Repo>/<folder>` from the workspace root; after removing one, run it with no arguments.

## Migrations in the build

The workspace `Directory.Build.props` and `Directory.Build.targets` exclude `Migrations\**\*.cs` (except `*ModelSnapshot.cs`) from `Entities` so plain builds do not compile hundreds of MB of Designer files. Keep `ImportDirectoryBuildProps` and `ImportDirectoryBuildTargets` enabled.

In a fast-build worktree, passing `-p:CustomAfterMicrosoftCommonTargets=<ws>\ai-project\tools\fast-build-migrations.targets` adds only the post-baseline `Migrations\**\*.cs` (excluding `*.Designer.cs` and snapshots). Never pass that file in the task worktree or main checkout (there it would compile every old migration). A Designer file error is not caught by this build.

The base branch also removes `<DocumentationFile>BoApi.xml</DocumentationFile>` from `BoApi/BoApi/BoApi.csproj` so Debug builds keep `BoApi.xml` clean in `Ticketing` and `Stock`.

## Build cache (`bin/` and `obj/`)

A new worktree copies `bin/` and `obj/` from the base worktree via `Copy-BuildCache.ps1` (preserving timestamps — never touch copied files; never commit `bin/` or `obj/` into `local/fast-build`).

Measured on 2026-11-25 (`dotnet build -c Debug BoApi/BoApi/BoApi.csproj`, warm compiler server):

| Repo | Base build (refresh) | New worktree, no cache | New worktree, cache copied (copy time) | No-change build |
|---|---|---|---|---|
| Membership | 65 s | 81 s | 28 s | 18 s |
| Ticketing | 38 s | 24 s | 19 s (2 s) | 5 s |
| Stock | 40 s | 24 s | 20 s (4 s) | 7 s |

When `Start-FastBuild.ps1` reports a stale or missing cache marker, refresh once in the base worktree:

```
dotnet build -c Debug <base-worktree>\BoApi\BoApi\BoApi.csproj -p:CustomAfterMicrosoftCommonTargets=<ws>\ai-project\tools\fast-build-migrations.targets
pwsh -NoProfile -File ai-project/tools/Copy-BuildCache.ps1 -From <base-worktree> -Mark
```

A stale cache is still correct (changed projects rebuild), only slower.

## Manual fallback (only if `Start-FastBuild.ps1` cannot run)

Register the folder with `Sync-VsCodeIgnoredRepos.ps1 -Add` first, then run through the git gateway: `worktree add --no-track -b fast-build-<task> <path> local/fast-build`, `config branch.fast-build-<task>.pushRemote no-push-local-branch`, `Copy-BuildCache.ps1`, `merge --no-edit local/fast-build`, `merge --no-edit <task-branch>`. To keep an unrelated uncommitted file out of a merge, stash only that path with `git stash push -m "<unique-tag>" -- <path>`, merge, then `git stash apply <sha>` and drop that entry.

## Create or recreate the base

Do this only when `local/fast-build` does not exist yet, or the user asks to move the baseline date. First-run details: `documentation/plan-tasks/jt-Claude-Workspace/079-bitbucket-deploy-pipeline-improvement/log.md`.

1. Pick the base commit: `git -C <git-root> log --first-parent -1 --before="<date>" --format=%H origin/<devBranch>` (fetch first; never `pull` the main checkout).
2. Register the folder with VS Code, then `git -C <git-root> worktree add --no-track -b local/fast-build <ws>\worktree\wt-<Repo>\fast-build <commit>`, then `git config branch.local/fast-build.pushRemote no-push-local-branch`. Verify `rev-parse --show-toplevel`, `branch --show-current`, `status --short`, `remote -v`, and that `git push --dry-run` fails.
3. Delete only EF migration code: `git ls-files -z 'BoApi/Entities/Migrations/*.cs' | xargs -0 rm` inside the worktree (keep `Stock` `Migrations/ArchiveDb/*.sql` and `BoApi/Resources/sql_init_*.sql`).
4. For each DbContext (from `[DbContext(typeof(...))]` of the old snapshots):
   - `dotnet ef migrations add Baseline --context <Ctx> --project BoApi/Entities/Entities.csproj --startup-project BoApi/BoApi/BoApi.csproj --output-dir Migrations[/<Sub>] --namespace Entities.Migrations[.<Sub>]`
   - `python ai-project/tools/Set-EfBaseline.py BoApi/Entities <Sub> <yyyyMMdd>000000`
   - Verify the new id is greater than the last old migration of that DbContext.
5. Remove `<DocumentationFile>BoApi.xml</DocumentationFile>` from `BoApi/BoApi/BoApi.csproj` (Debug `PropertyGroup`) and commit alone: `"Do not generate the XML documentation file in fast build"`. Verify with `dotnet msbuild BoApi/BoApi/BoApi.csproj -getProperty:DocumentationFile -p:Configuration=Debug`.
6. Check snapshots with `git status` (untouched = identical), commit `"Squash EF migrations into a local baseline for fast build"`, merge `origin/<devBranch>`, and refresh the build cache.

Known DbContexts (re-check when recreating):
- `Stock`: `ApiDbContext` (root), `CustomerDbContext` (`CustomerDb`), `TransactionDbContext` (`TransactionDb`).
- `Ticketing`: `ApiDbContext` (root), `LogDbContext`, `TicketingCustomerDbContext`, `TicketingDbContext`, `TicketingTransactionDbContext`, `TransactionDbContext`.
- `Membership`: `CustomerDbContext` (`CustomerDb`), `LogDbContext` (`LogDb`).
