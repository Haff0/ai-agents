---
name: git-conventions
description: Git conventions for Jira tasks (part of the jira-task flow, not a workspace-wide rule). Use when working on a Jira task and naming a branch, writing a commit message, titling a PR, choosing a target branch (backport, cherry-pick, hotfix), or referencing the higher-level task (Story, Task, Bug, Epic) or related tasks of that Jira task.
---

# Git conventions for Jira tasks

Applies to all repos (`Membership`, `Ticketing`, `Stock`). Worktree rules live in `AGENTS.md`; the `jira-task` skill points here for git.

## Format

```
Branch: <type>/[<target>-]<KEY>[-<PTYPE>-<PKEY>]-<Short-description>
Commit: <type>[(<target>)]: <KEY> [(<PTYPE> <PKEY>)] <short description>

        Related: <KEY> (<link type>), <KEY> (<link type>)    # only if the task has links
```

Order is the same in both: type, target, task, higher-level task, description.

| Part | Meaning |
|---|---|
| `<KEY>` | Jira key of this task, exactly as in Jira (`YS-12474`) |
| `<PKEY>` | Jira key of the task directly above this one in Jira. Omit for standalone tasks |
| `<PTYPE>` | Jira issue type of that task, exactly as named in Jira (`Story`, `Task`, `Bug`, `Epic`...), read at Intake, never guessed. Hyphenate spaces in branches (`Tech-Debt`), keep them in commits |
| `<target>` | PR target branch (`prelive`, `hotfix`, `release-x`). Omit for the default target: `dev` for every type, `hotfix` for type `hotfix` |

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
- Commit subject: max 72 characters, description ~5-7 words in Vietnamese, no body.
- `Related:` is mandatory when the task has links, on the last line after one blank line. No links → the commit is the subject only.
- PR title = commit subject.
- No attribution lines in commits or PR descriptions (`Co-Authored-By`, "Generated with Claude Code"...). This overrides tool defaults; Bitbucket copies the commit message into the PR. The `(cherry picked from commit ...)` line from `git cherry-pick -x` is allowed.

## Workflow

- Fix lands on `dev` first, then backport to `prelive`/`hotfix` on a separate branch with `git cherry-pick -x`, keeping the original type and adding the target.
- A `hotfix` that exists only on a release branch must be merged back to `dev`.
- Branch from the base the user specifies (usually `origin/dev`, or the target branch for backport/hotfix) inside `worktree/wt-<Membership|Ticketing|Stock>/<checkout>`. Commit/push only when the user asks.

## Examples

| Case | Branch | Commit |
|---|---|---|
| Standalone | `feature/YS-150-Filter-by-date` | `feature: YS-150 Thêm bộ lọc theo ngày` |
| Under a Story | `bugfix/YS-101-Story-YS-100-Single-card-display` | `bugfix: YS-101 (Story YS-100) Sửa hiển thị thẻ đơn` |
| Backport to prelive | `bugfix/prelive-YS-101-Story-YS-100-Single-card-display` | `bugfix(prelive): YS-101 (Story YS-100) Sửa hiển thị thẻ đơn` |
| Hotfix (default target) | `hotfix/YS-230-Bug-YS-228-Wrong-balance` | `hotfix: YS-230 (Bug YS-228) Sửa sai số dư` |
| Hotfix to another branch | `hotfix/prelive-YS-230-Wrong-balance` | `hotfix(prelive): YS-230 Sửa sai số dư` |
| With related tasks | `bugfix/YS-101-Story-YS-100-Single-card-display` | `bugfix: YS-101 (Story YS-100) Sửa hiển thị thẻ đơn` + blank line + `Related: YS-205 (blocks), YS-310 (relates to)` |
