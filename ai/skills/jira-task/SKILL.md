---
name: jira-task
description: Use when the user gives a Jira key/link (such as ABC-123) or asks to read, research, analyze, fix or review a Jira ticket in this workspace. Contains only the Jira-specific parts (intake, Jira rules, log directory); the 6-step process and logging rules live in the `task-workflow` skill.
---

# Jira task - the task source is Jira

> Paths in angle brackets such as `<plans-dir>`, `<project>` and `<repo>` are project settings; resolve them from [ai/project.json](../../project.json).

**You must read and follow [`task-workflow`](../task-workflow/SKILL.md)** for the 6-step process and logging rules. This file only adds the Jira-specific parts.

## Log directory

`<jira-tasks-dir>/jt-<repo>/<key-lowercase>/` (for example `<jira-tasks-dir>/jt-<repo>/abc-123/`), where `<repo>` is the main repo the task changes (one of `repos` in `ai/project.json`), so logs are split by repo.

- `<root>` = `<jira-tasks-dir>`
- Template: `ai/tools/templates/task-log.md` (used by `Start-JiraTask.ps1`)
- Tracking table: `<jira-tasks-dir>/README.md`

## Step 1 - Intake from Jira

Fetch the issue with `twg` or Atlassian MCP (`getJiraIssue`; use JQL/changelog if `parent`/`issuelinks` are missing). Do not run legacy Jira REST scripts with hardcoded tokens (`COR-0027`). Read Description, Comments, Attachments and linked issues.

Then create the log (and, for code changes, the worktree) in one call; run it in the background when `-Branch` is given. Omit `-Branch` for read-only tasks; the branch name follows the project's git conventions.

```
pwsh -NoProfile -File ai/tools/Start-JiraTask.ps1 -Key <KEY> -Repo <repo> -Title <title> -Request <one sentence> [-Branch <branch>]
```

Log (3-5 lines, do not paste the ticket): requirement in one sentence, expected vs actual, environment (UAT/Live), assignee, contradictions/missing information.

## Jira-specific rules

- Record the parent task (with its issue type: Story, Task, Bug, Epic) and related tasks (relates/blocks/is blocked by/duplicates, taken at Intake) in the "Thông tin task" (task info) section of the log. When creating a branch, writing a commit message, titling a PR or choosing a target branch (backport, hotfix), follow the project's git conventions (the `git-conventions` project skill under `projectSkillsDir` in `ai/project.json`, when the project has one), using the Jira key.
- The log directory (and any research/evidence files) lives under `<docs-dir>/`, so it is always written on `main` and committed and pushed to `origin/main` per `ai/rules/worktree.md`, even though the task's code changes live in a repo worktree. Never keep the log only in a code worktree or leave it unpushed.
- Do not change Jira (transition, comment) unless the user explicitly asks. If you do, log it with the result.
- Do not record PII from Jira comments or DB data in the log; mask or drop it.
- Step 5 (Verification): prefer reproducing the failure as described in the ticket (red) then green.
- Step 6 (Handover): one entry; state what is unverified (UAT, DB...) and the owner of the next action.

## End of turn

Follow "End of every working turn" in `task-workflow` (`Finish-Task.ps1 -Source jira -Id <KEY> -Repo <repo> ...`). The `Log:` link is `<jira-tasks-dir>/jt-<repo>/<key>/log.md`.
