---
name: fast-build
description: Build and test Membership, Ticketing, Stock, Partner or ecr-tms-api quickly. Do it in a worktree on a branch `fast-build-<task>` cut from the local base branch `local/fast-build` (all old EF migrations squashed into one empty Baseline per DbContext), not in the task worktree. This skill also owns the base branch `local/fast-build` itself. Adding a new EF migration is a different skill (`add-migration`). Applies only inside the ai-agents workspace and the repos listed in `ai/project.json` under `repos`; never use it for any other project. Use whenever a build or test of these repos is needed, or when the user asks to create, refresh or use a fast-build worktree.
---

<!-- Auto-synced from ai-project/skills/fast-build/SKILL.md by ai/tools/Sync-SkillRedirects.ps1. Edit the canonical file only. -->
# Fast build worktree

> Architecture, cache benchmarks, manual fallback and baseline recreation live in [references/maintenance.md](../../../ai-project/skills/fast-build/references/maintenance.md) — read it only when refreshing the base/cache or creating `local/fast-build`.

## Scope

- Applies to `Membership`, `Ticketing`, `Stock`, `Partner` and `ecr-tms-api` in this workspace. `Partner` and `ecr-tms-api` do not carry the large BoApi migration set, so their `local/fast-build` is a plain branch of `origin/<devBranch>` (no Baseline squash): create it with `git branch local/fast-build origin/<devBranch>` in `src/<Repo>` (`devBranch` in `ai-project/repos.json`; `origin/develop` for `Partner`, `origin/dev` for `ecr-tms-api`); `Start-FastBuild.ps1` keeps it up to date. The build project is `buildProject` in `ai-project/repos.json` (`ECR.TMS.API/ECR.TMS.API.csproj` for `ecr-tms-api`).
- Every build or test runs in `worktree\wt-<Repo>\fast-build-<task>` (enforced by `ai/hooks/build-guard-hook.ps1`). Never build in `src/<Repo>`, the task worktree, or the base worktree (except cache refresh).
- Permission rules live solely in `ai/rules/build-test.md` ("Được phép tự động chạy"): build/test inside `fast-build-<task>` is pre-authorized after code changes; run it as step 5 verification without asking again.
- New EF migrations use the `add-migration` skill (`migration-<task>`).

## Prepare, build and test

Run scripts from the main workspace checkout (`<ws>\ai-project\tools\...`), not from a root-repo worktree.

1. **Fast path (recommended for Step 5 verification):** Run `pwsh -NoProfile -File ai-project/tools/Deliver-JiraTask.ps1 -Worktree <task-worktree> -NoPush [-TestProjects <csproj...>]` — it runs `Start-FastBuild.ps1` (with 5-min `FETCH_HEAD` cache and working-tree overlay), builds/tests, and saves a SHA-256 build fingerprint so Step 6 (`Deliver-JiraTask.ps1` with `-CommitMessage`) skips rebuilding automatically if code did not change.
2. **Prepare manually when needed** (fetches/updates base with 5-min TTL, creates or reuses `fast-build-<task>`, merges `local/fast-build` + `<task-branch>`, and automatically overlays uncommitted changes from `<task-worktree>` with clean gitdir backups):
   ```
   pwsh -NoProfile -File ai-project/tools/Start-FastBuild.ps1 -Repo <Repo> -Task <task> -TaskBranch <task-branch> [-TaskWorktree <path>] [-SkipBaseUpdate] [-ForceFetch] [-NoSyncWorkingTree]
   ```
   Stops with exit code `2` on merge conflict (resolve in `<fast-build-task>`, commit there, then build).

   - **Always add `-Root <ws>`** (the main workspace checkout) when your shell is inside a task worktree or a fast-build worktree: without it the script resolves the root from the current folder and fails with `Missing ...\ai\project.json`. Pass the Jira key as `-Task` (same name as `Deliver-JiraTask.ps1` uses) so cleanup finds the worktree.
   - **Stale `fast-build-<task>` after the task branch merged `dev` again** (`Start-FastBuild.ps1` ends with exit code `2` on files you already resolved in the task branch): do not copy files by hand. Remove and recreate it: `Stop-FastBuild.ps1 -Repo <Repo> -Task <task> -TaskBranch <task-branch> [-Root <ws>]` (refuses when the worktree is dirty or holds unique commits; then stop and ask), then run `Start-FastBuild.ps1` again.
   - **After merging `dev` into the task branch, build once, not once per error:** list what `dev` renamed, moved or re-signed (`diff --name-status -M <merge-base> origin/<devBranch>`), grep the task branch for those names and fix them all, then build. Fix compile errors before the push so no commit that fails to build reaches the PR.
   - Keep the `dotnet` command free of the task worktree's path; copy or sync files in a separate command (`build-guard` blocks a command that names both).

3. **Build or test in the background** inside `<fast-build-task>` only (pass absolute paths, write output to a temp log file, do not poll/sleep, run build and test sequentially because they share `obj/`):
   ```
   dotnet build -c Debug <fast-build-task>\BoApi\BoApi\BoApi.csproj -p:CustomAfterMicrosoftCommonTargets=<ws>\ai-project\tools\fast-build-migrations.targets *> <log> ; "exit=$LASTEXITCODE" | Add-Content <log>
   ```
   Tests use the same property without `--no-build`:
   ```
   dotnet test <test-project> -p:CustomAfterMicrosoftCommonTargets=<ws>\ai-project\tools\fast-build-migrations.targets *> <log> ; "exit=$LASTEXITCODE" | Add-Content <log>
   ```
   Always keep `-p:CustomAfterMicrosoftCommonTargets=...` on every fast-build (never pass it in a task worktree or main checkout).

3. **Log & keep:** Read the tail of `<log>` and record the exact command and result in the task log (noting it ran on the squashed baseline; post-baseline `Up`/`Down` compile, `*.Designer.cs` is not compiled). Keep `fast-build-<task>` between builds of the same task until the task branch is pushed.

## Clean up when the task branch is pushed

Right after pushing the task branch (or automatically via `ai-project/tools/Deliver-JiraTask.ps1`), remove both `fast-build-<task>` and `migration-<task>`:

```
pwsh -NoProfile -File ai-project/tools/Stop-FastBuild.ps1 -Repo <Repo> -Task <task> -TaskBranch <task-branch>
```

It restores any working-tree overlay first, checks that the worktree is clean and has no unique commits (`git cherry <task-branch> <branch> local/fast-build`), removes the worktree and branch, and refreshes VS Code's ignore list. Log the cleanup in `log.md`.

## Hotfix and prelive branches

`local/fast-build` tracks each repo's `devBranch`. A `hotfix/`, `prelive/` or `release/` branch often targets an older baseline or different `TargetFramework` (e.g. `netcoreapp3.1` vs `net10.0`).

1. **Never guess.** Check real facts through the git gateway (or run `Deliver-JiraTask.ps1 -DryRun`):
   - `git show local/fast-build:BoApi/BoApi/BoApi.csproj` (`<TargetFramework>`)
   - `git rev-list --left-right --count local/fast-build...<task-branch>`
2. **Do not merge diverged hotfix/prelive branches into `local/fast-build`** (`Start-FastBuild.ps1` refuses them by default).
3. Report the checked `TargetFramework` and divergence to the user first; once approved, run:
   ```
   pwsh -NoProfile -File ai-project/tools/Invoke-HotfixBuild.ps1 -Worktree <task-worktree> -Reason "<checked TFM and divergence>"
   ```

## Limits

- Never touch any database (`database update` or DB scripts).
- Never push `local/fast-build` or `fast-build-<task>` (local only, `pushRemote = no-push-local-branch`).
- Do not run the app from a fast-build worktree (`BoApi.xml` is disabled for Swagger XML comments); run the app from the task worktree (per `ai/rules/build-test.md`).
