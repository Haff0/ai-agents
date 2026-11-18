---
name: jira-task
description: Use when the user gives a Jira key/link (such as YT-2597, DEP-308, RAIL-1099) or asks to read, research, analyze, fix or review a Jira ticket in this workspace. Contains only the Jira-specific parts (intake, Jira rules, log directory); the 6-step process and logging rules live in the `task-workflow` skill.
---

# Jira task - the task source is Jira

> Paths in angle brackets such as `<plans-dir>`, `<project>` and `<repo>` are project settings; resolve them from [ai/project.json](../../project.json).

**You must read and follow [`task-workflow`](../task-workflow/SKILL.md)** for the 6-step process and logging rules. This file only adds the Jira-specific parts.

## Log directory

`<jira-tasks-dir>/jt-<repo>/<key-lowercase>/` (for example `<jira-tasks-dir>/jt-<repo>/ys-12474/`), where `<repo>` is the main repo the task changes (one of `repos` in `ai/project.json`), so logs are split by repo.

- `<root>` = `<jira-tasks-dir>`
- Template: `<jira-tasks-dir>/_template/log.md`
- Tracking table: `<jira-tasks-dir>/README.md`

## Step 1 - Intake from Jira

Fetch the issue with the Atlassian MCP `getJiraIssue`, or `Script/get_jira_details.ps1 -IssueKey <KEY>`. Read Description, Comments, Attachments and linked issues.

Log: requirement summary, expected vs actual, environment (UAT/Live), assignee, contradictions/missing information.

## Jira-specific rules

- Record the parent task (with its issue type: Story, Task, Bug, Epic) and related tasks (relates/blocks/is blocked by/duplicates, taken at Intake) in the "Thông tin task" (task info) section of the log. When creating a branch, writing a commit message, titling a PR or choosing a target branch (backport, hotfix), follow the project's git conventions (the `git-conventions` project skill under `projectSkillsDir` in `ai/project.json`, when the project has one), using the Jira key.
- The log directory (and any research/evidence files) lives under `<docs-dir>/`, so it is always written on `main` and committed and pushed to `origin/main` per `ai/rules/worktree.md`, even though the task's code changes live in a repo worktree. Never keep the log only in a code worktree or leave it unpushed.
- Do not change Jira (transition, comment) unless the user explicitly asks. If you do, log it with the result.
- Do not record PII from Jira comments or DB data in the log; mask or drop it.
- Step 5 (Verification): prefer reproducing the failure as described in the ticket (red) then green.
- Step 6 (Handover): state clearly what is unverified (UAT, DB...) and the owner of the next action.

## End of turn

Update the task's row in `<jira-tasks-dir>/README.md`, then commit and push the task's `<docs-dir>/` files to `main` as in `task-workflow` (record hash and push result in the log). The link in the chat reply is `<jira-tasks-dir>/jt-<repo>/<key>/log.md`.
