---
name: git-conventions
description: Git conventions for Jira tasks (part of the jira-task flow, not a workspace-wide rule). Does NOT apply to front-end (FE) tasks - skip this skill entirely for them. Use when working on a Jira task and naming a branch, writing a commit message, titling a PR, choosing a target branch (backport, cherry-pick, hotfix), or referencing the higher-level task (Story, Task, Bug, Epic) or related tasks of that Jira task.
---

<!-- Auto-synced from ai-project/skills/git-conventions/SKILL.md by ai/tools/Sync-SkillRedirects.ps1. Edit the canonical file only. -->
# Git conventions for Jira tasks

Applies to all repos (`Membership`, `Ticketing`, `Stock`, `Partner`). Worktree rules live in `AGENTS.md`; the `jira-task` skill points here for git.

## Scope: front-end (FE) tasks are excluded

If the task is a front-end (`FE`) task, ignore this whole skill: do not use its branch, commit, PR title, target branch, `Related:` or PR destination rules. Check the ticket title/description for `FE` or `BE` at Intake; tasks targeting the four BE (.NET) repos (`Membership`, `Ticketing`, `Stock`, `Partner`) default to `BE` unless marked `FE`. Ask only when it is genuinely unclear whether the work belongs to BE or FE.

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
| `Partner` | `develop` |
| `ecr-tms-api` | `dev` |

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
- **Never create a PR directly into `master` or `master-*`**: changes to live always go through a task's `hotfix` or `release` branch, then a single PR from `hotfix`/`release` into `master*`.
- A `hotfix` that exists only on a release branch must be merged back to `dev`.
- **Two tasks with identical code changes worked on together**: combine into one branch, one commit and one PR instead of splitting duplicate PRs.
- **Before every commit meant for a PR:** scan the diff against `ai-project/skills/pr-comments/review-patterns.md` (section "Chung" and the repo's section) and fix matches first. These are the findings reviewers and CodeRabbit already raised on earlier PRs; fixing them before push is the point of that file. Mention in the handover only the patterns that matched.
- Branch from the base the user specifies (usually `origin/<dev branch>` of the repo, or the target branch for backport/hotfix) inside `worktree/wt-<Membership|Ticketing|Stock|Partner>/<checkout>`. Commit/push only when the user asks.

## Pull request link and destination

Whenever you push a branch, create a PR, or hand the user a link to open a PR, set the destination yourself (from "Dev branch per repo" above, unless hotfix/backport/user says otherwise) and clean up `fast-build-<task>`/`migration-<task>` right after push (`Stop-FastBuild.ps1`).

- **Default when the user says "commit build push pr", "commit push pr" or "pr":** prefer `pwsh -NoProfile -File ai-project/tools/Deliver-JiraTask.ps1 -Worktree <path> [-CommitMessage "..."] [-Destination <dest>] [-SkipBuild] [-DryRun]` (runs commit checks, `fast-build` or hotfix TFM check, `scripts/new-bitbucket-pr.ps1` with `-DryRun` first, moving the Jira task to `Code Review` with `acli` once the PR exists, only from `In Progress` or `In Development` (`-JiraFromStatuses` to change the allowed list, `-JiraReviewStatus` to change, `-NoJiraTransition` to skip; a failed move is only a warning), `Stop-FastBuild.ps1`, and clean worktree removal in one command). It first scans for secrets; a high-risk change stops with `review-required` until agent `change-reviewer` has reviewed it and `-ReviewFingerprint <value from its answer>` is passed. For PR-only calls, run `scripts/new-bitbucket-pr.ps1` with `-DryRun` first, then for real; never print credentials or pass `-Description`.
- **Fallback link:** only when the script reports missing credentials/API error, or after push without a PR request, build `https://bitbucket.org/<workspace>/<repo>/pull-requests/new?source=<branch>&dest=<dest-branch>&t=1` (from `git remote get-url origin`) and state the destination branch in plain words. Never forward Bitbucket's raw push link (missing `dest=`), and never open a browser.

## Examples

| Case | Branch | Commit |
|---|---|---|
| Standalone | `feature/YS-150-Filter-by-date` | `feature: YS-150 Add filter by date` |
| Under a Story | `bugfix/YS-101-Story-YS-100-Single-card-display` | `bugfix: YS-101 (Story YS-100) Fix single card display` |
| Backport to prelive | `bugfix/prelive-YS-101-Story-YS-100-Single-card-display` | `bugfix(prelive): YS-101 (Story YS-100) Fix single card display` |
| Hotfix (default target) | `hotfix/YS-230-Bug-YS-228-Wrong-balance` | `hotfix: YS-230 (Bug YS-228) Fix wrong balance` |
| Hotfix to another branch | `hotfix/prelive-YS-230-Wrong-balance` | `hotfix(prelive): YS-230 Fix wrong balance` |
| With related tasks | `bugfix/YS-101-Story-YS-100-Single-card-display` | `bugfix: YS-101 (Story YS-100) Fix single card display` + blank line + `Related: YS-205 (blocks), YS-310 (relates to)` |
