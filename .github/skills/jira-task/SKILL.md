---
name: jira-task
description: Use when the user gives a Jira key/link (such as ABC-123) or asks to read, research, analyze, fix or review a Jira ticket in this workspace. Contains only the Jira-specific parts (intake, Jira rules, log directory); the 6-step process and logging rules live in the `task-workflow` skill.
---

<!-- Auto-synced from ai/skills/jira-task/SKILL.md by ai/tools/Sync-SkillRedirects.ps1. Edit the canonical file only. -->
# Jira task - the task source is Jira

> Paths in angle brackets such as `<plans-dir>`, `<project>` and `<repo>` are project settings; resolve them from [ai/project.json](../../../ai/project.json).

**Follow [`task-workflow`](../../../ai/skills/task-workflow/SKILL.md)** for the shared six-step process and logging rules. This file covers Jira-specific intake, records, and handover details.

## Log directory

`<jira-tasks-dir>/jt-<repo>/<key-lowercase>/` (for example `<jira-tasks-dir>/jt-<repo>/abc-123/`), where `<repo>` is the main repo the task changes (one of `repos` in `ai/project.json`), so logs are split by repo.

- `<root>` = `<jira-tasks-dir>`
- Template: `ai/tools/templates/task-log.md` (used by `Start-JiraTask.ps1`)
- Tracking table: `<jira-tasks-dir>/README.md`

## Step 1 - Intake from Jira

Fetch the issue with `twg` or Atlassian MCP (`getJiraIssue`; use JQL/changelog if `parent`/`issuelinks` are missing). Do not run legacy Jira REST scripts with hardcoded tokens (`COR-0027`). Read Description, Comments, Attachments and linked issues.

Always name the fields you need; `view: evidence` and unfiltered results are mostly metadata:

- Main issue: `getJiraIssue` with `fields: ["summary","description","status","issuetype","parent","issuelinks","assignee","priority","attachment"]`; add custom field IDs only when the requirement is missing from these. Comments come from `listJiraIssueComments`.
- Parent: `getJiraIssue` with `fields: ["summary","description","status"]`; read its comments when the requirement is unclear or contradictory.
- Siblings: one JQL search (`parent = <PARENT-KEY>`) with `fields: ["summary","status"]`. Open a sibling's description only when the task depends on it.

Which tool (measured on one issue, 2026-12-09):

- Reading the requirement (description, comments): Atlassian MCP as above, or `twg jira workitem get <KEY>` in its default text output (about 6 KB). Both keep the description's headings, lists and code blocks.
- Quick facts in a script or check (summary, status, assignee): `acli jira workitem view <KEY> --fields "summary,status,assignee"` in plain text (about 3 KB). Its plain-text description loses headings and line breaks, so do not read the requirement from it.
- Do not read an issue as JSON from `acli` (`--json`) or `twg` (`--output json`): 27-35 KB per issue, mostly avatars, metadata and ADF, even with `--fields`.

Create the log and, for code changes, the worktree in one call. Omit `-Branch`/`-Type` for read-only tasks. Use `-Type` + `-BranchDescription` (and optional parent/target/related fields) to generate Git names, or pass `-Branch` explicitly.

```
pwsh -NoProfile -File ai/tools/Start-JiraTask.ps1 -Key <KEY> -Repo <repo> -Title <title> -Request <one sentence> [-Type <type> -BranchDescription "<short english desc>" | -Branch <branch>]
```

Log (3-5 lines, do not paste the ticket): requirement in one sentence, expected vs actual, environment (UAT/Live), assignee, contradictions/missing information.

## Jira-specific rules

- Record the parent task (with its issue type: Story, Task, Bug, Epic) and related tasks (relates/blocks/is blocked by/duplicates, taken at Intake) in the "Thông tin task" (task info) section of the log. When creating a branch, writing a commit message, titling a PR or choosing a target branch (backport, hotfix), follow the project's git conventions (the `git-conventions` project skill under `projectSkillsDir` in `ai/project.json`, when the project has one), using the Jira key.
- The log directory (and any research/evidence files) lives under `<docs-dir>/`, so it is always written on `main` and committed and pushed to `origin/main` per `ai/rules/worktree.md`, even though the task's code changes live in a repo worktree. Never keep the log only in a code worktree or leave it unpushed.
- Do not change Jira (transition, comment) unless the user explicitly asks. If you do, log it with the result. Exception: after the PR is created, `Deliver-JiraTask.ps1` moves the task to `Code Review` by itself, only from `In Progress` or `In Development` (`-NoJiraTransition` to skip); log its `jira` result.
- Do not record PII from Jira comments or DB data in the log; mask or drop it.
- For client/environment bugs (live or pre-live): `git fetch` and inspect the deployed branch for that environment (for example `origin/master-<client>`) at Step 2 and record its SHA; never ask to query a live DB (workspace has no live DB access).
- Step 5 (Verification): prefer reproducing the failure as described in the ticket (red) then green.
- Step 6 (Handover): state what is unverified (UAT, DB...) and the owner of the next action.

## Agent mode

Keyword `jira agents` in the request, or an explicit request for the paired orchestrator (`Invoke-JiraOrchestrator.ps1`): also use the [`jira-agents`](../../../ai/skills/jira-agents/SKILL.md) skill. Without that, do the task yourself.

## End of milestone

Use `Finish-Task.ps1 -Source jira -Id <KEY> -Repo <repo> ...` as described in `task-workflow`. The log is `<jira-tasks-dir>/jt-<repo>/<key>/log.md`.
