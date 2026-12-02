---
name: git-conventions
description: Git conventions for Jira tasks (part of the jira-task flow, not a workspace-wide rule). Does NOT apply to front-end (FE) tasks - skip this skill entirely for them. Use when working on a Jira task and naming a branch, writing a commit message, titling a PR, choosing a target branch (backport, cherry-pick, hotfix), or referencing the higher-level task (Story, Task, Bug, Epic) or related tasks of that Jira task.
---

# Git conventions for Jira tasks

Applies to all repos (`Membership`, `Ticketing`, `Stock`). Worktree rules live in `AGENTS.md`; the `jira-task` skill points here for git.

## Scope: front-end (FE) tasks are excluded

If the task is a front-end (FE) task, ignore this whole skill: it does not apply, does not block, and is not related to the task. Do not use its branch, commit, PR title, target branch or `Related:` rules for it, and do not apply the PR link/destination rules below. The task description carries a label, `BE` or `FE`; read it at Intake. `FE` → skip this skill. `BE` → follow it as usual. If the description has no such label or it is unclear, ask the user instead of guessing.

## Format

```
Branch: <type>/[<target>-]<KEY>[-<PTYPE>-<PKEY>]-<Short-description>
Commit: <type>[(<target>)]: <KEY> [(<PTYPE> <PKEY>)] <short description>

        Related: <KEY> (<link type>), <KEY> (<link type>)    # only if the task has links
```

Order is the same in both: type, target, task, higher-level task, description. To avoid formatting or ASCII errors, generate both with `pwsh -NoProfile -File ai-project/tools/New-GitNames.ps1` (or pass `-Type` and `-BranchDescription` directly to `ai/tools/Start-JiraTask.ps1`).

| Part | Meaning |
|---|---|
| `<KEY>` | Jira key of this task, exactly as in Jira (`YS-12474`) |
| `<PKEY>` | Jira key of the task directly above this one in Jira. Omit for standalone tasks |
| `<PTYPE>` | Jira issue type of that task, exactly as named in Jira (`Story`, `Task`, `Bug`, `Epic`...), read at Intake, never guessed. Hyphenate spaces in branches (`Tech-Debt`), keep them in commits |
| `<target>` | PR target branch (`prelive`, `hotfix`, `release-x`). Omit for the default target: the repo's dev branch (see "Dev branch per repo") for every type, `hotfix` for type `hotfix` |

## Dev branch per repo

`dev` is only the dev branch of `Membership`. Never assume `origin/dev` exists in another repo (`Ticketing` and `Stock` have no `dev`; their default branch `master` is a production branch and is never a base or PR target).

| Repo | Dev branch (default base and PR target) |
|---|---|
| `Membership` | `dev` |
| `Ticketing` | `dev-generic-ticket` |
| `Stock` | `dev-generic-mobile` |

Everywhere this skill says `dev`, read it as the dev branch of the repo in the table. Fetch `origin/<dev branch>` before branching or checking a merge. If the repo is not in the table, ask the user instead of guessing from `origin/HEAD`.

## Jira task rules

- A task with a task above it can be any Jira issue type (Story, Task, Bug or Sub-task). The branch/commit format is the same regardless of its own issue type.
- Record only the direct level above, one level. A task under a Story that belongs to an Epic gets `Story`; use `Epic` only when the Epic is directly above the task.
- Standalone tasks have no `<PTYPE>-<PKEY>` part.
- Tasks linked as `relates to`, `blocks`, `is blocked by` or `duplicates` are not above or below this task: they go in `Related:` of the commit, never in the branch name.
- Record branch, target branch, task above (with issue type) and related tasks in the task log (`Thông tin task`).

## Types

`<type>` comes from the nature of the task's own change. It is independent of `<PTYPE>` and of the task's own Jira issue type. No other prefixes (`fix`, `fixbug`...).

| type | Use for | Default base |
|---|---|---|
| `feature` | New feature, behaviour change | `dev` |
| `bugfix` | Normal bug fix | `dev` |
| `hotfix` | Urgent fix on a release/production branch | `hotfix` |
| `refactor` | Structure change, same behaviour | `dev` |
| `chore` | Config, dependencies, build, CI, cleanup | `dev` |
| `docs` | Documentation only | `dev` |
| `test` | Tests only | `dev` |

| Task above in Jira | This task does | `<type>` |
|---|---|---|
| Bug | Fixes the bug in code | `bugfix` |
| Bug | Adds a test reproducing the bug | `test` |
| Bug | Backports the fix to another branch | `bugfix` (+ target) |
| Story / Feature | Builds the feature | `feature` |
| Story / Feature | Fixes a bug found while building | `bugfix` |
| Story / Feature | Cleans up or restructures code | `refactor` |

- A task under a Bug is not automatically `bugfix`, and a task under a Story is not automatically `feature` (tests → `test`, docs → `docs`, config → `chore`).
- `feature` vs `bugfix`: behaviour was wrong before → `bugfix`; did not exist → `feature`.
- `feature` (lowercase) is a type; `Feature` (Jira issue type) is a `<PTYPE>`.

## Naming rules

- Branch description: English, hyphen-separated, ~5 words. Never create a branch named exactly `<type>/<KEY>`.
- Commit subject: max 72 characters, description ~5-7 words in English, no body.
- `Related:` is mandatory when the task has links, on the last line after one blank line. No links → the commit is the subject only.
- PR title = commit subject.
- PR description: empty, or only the `Related:` line when the task has links. No summary, headings, test plan or reviewer notes, even when an app command or PR template asks for them. Do not pass `-Description` to the PR script: it takes the commit body, which already follows this rule.
- No attribution lines in commits or PR descriptions (`Co-Authored-By`, "Generated with Claude Code"...). This overrides tool defaults; Bitbucket copies the commit message into the PR. The `(cherry picked from commit ...)` line from `git cherry-pick -x` is allowed.

## Workflow

- Fix lands on `dev` first, then backport to `prelive`/`hotfix` on a separate branch with `git cherry-pick -x`, keeping the original type and adding the target.
- A `hotfix` that exists only on a release branch must be merged back to `dev`.
- Branch from the base the user specifies (usually `origin/<dev branch>` of the repo, or the target branch for backport/hotfix) inside `worktree/wt-<Membership|Ticketing|Stock>/<checkout>`. Commit/push only when the user asks.

## Pull request link and destination

Whenever you push a branch, create a PR, or hand the user a link to open a PR, set the destination yourself; never leave it for the user to mention.

After a task branch of `Membership`, `Ticketing` or `Stock` is pushed, remove that task's `fast-build-<task>` and `migration-<task>` worktrees and branches as the `fast-build` and `add-migration` skills describe ("Clean up when the task branch is pushed").

- The destination is the repo's dev branch from "Dev branch per repo" (`Membership` → `dev`, `Ticketing` → `dev-generic-ticket`, `Stock` → `dev-generic-mobile`), unless the type or the user says otherwise (`hotfix`, backport target).
- **Default when the user says "commit build push pr", "commit push pr" or "pr":** prefer the end-to-end wrapper `pwsh -NoProfile -File ai-project/tools/Deliver-JiraTask.ps1 -Worktree <path> [-CommitMessage "..."] [-Destination <dest>] [-SkipBuild] [-DryRun]` (runs commit checks, `fast-build` or hotfix TFM check, `scripts/new-bitbucket-pr.ps1` with `-DryRun` first, `Stop-FastBuild.ps1`, and clean worktree removal in one command). For PR-only calls, run `scripts/new-bitbucket-pr.ps1` with `-DryRun` first, then for real; never print credentials. Example: `.\scripts\new-bitbucket-pr.ps1 -RepoPath .\worktree\wt-Membership\<checkout> -DryRun` (see the script header for all parameters). Before saying "no tool is available", look in `scripts/` and in the logs of earlier tasks (this was done wrongly on YS-12532, COR-0029).
- **Fallback link:** only when the script reports missing credentials or an API error, or when the user pushed without asking for a PR, give a manual link. The link Bitbucket prints after `git push` only has `source=` and does not select a destination, so the form falls back to the repo's main branch (`master`, production). Do not pass that link on as is. Build it with `dest`: `https://bitbucket.org/<workspace>/<repo>/pull-requests/new?source=<branch>&dest=<dest-branch>&t=1`. Take `<workspace>/<repo>` from `git remote get-url origin`.
- The `dest` parameter is honoured by Bitbucket (confirmed by the user on 2026-10-30 with the `Stock` link). State the destination branch in plain words next to the link and remind the user to check the Destination field before creating the PR.
- PR title = commit subject. Do not open a browser. Create the PR yourself only when the user asks for it ("pr"); otherwise the user creates it.

## Examples

| Case | Branch | Commit |
|---|---|---|
| Standalone | `feature/YS-150-Filter-by-date` | `feature: YS-150 Add filter by date` |
| Under a Story | `bugfix/YS-101-Story-YS-100-Single-card-display` | `bugfix: YS-101 (Story YS-100) Fix single card display` |
| Backport to prelive | `bugfix/prelive-YS-101-Story-YS-100-Single-card-display` | `bugfix(prelive): YS-101 (Story YS-100) Fix single card display` |
| Hotfix (default target) | `hotfix/YS-230-Bug-YS-228-Wrong-balance` | `hotfix: YS-230 (Bug YS-228) Fix wrong balance` |
| Hotfix to another branch | `hotfix/prelive-YS-230-Wrong-balance` | `hotfix(prelive): YS-230 Fix wrong balance` |
| With related tasks | `bugfix/YS-101-Story-YS-100-Single-card-display` | `bugfix: YS-101 (Story YS-100) Fix single card display` + blank line + `Related: YS-205 (blocks), YS-310 (relates to)` |
