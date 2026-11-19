---
name: jira-task
description: Use when the user gives a Jira key/link (such as YT-2597, DEP-308, RAIL-1099) or asks to read, research, analyze, fix or review a Jira ticket in the Claude workspace. Contains only the Jira-specific parts (intake, Jira rules, log directory); the 6-step process and logging rules live in the `task-workflow` skill.
---

# Jira task - the task source is Jira

**You must read and follow [`task-workflow`](../task-workflow/SKILL.md)** for the 6-step process and logging rules. This file only adds the Jira-specific parts.

## Log directory

`documentation/jira-tasks/jt-<Repo>/<key-lowercase>/` (for example `documentation/jira-tasks/jt-Membership/ys-12474/`), where `<Repo>` is the main repo the task changes (`Membership`, `Ticketing` or `Stock`), split by repo like `worktree/wt-<Repo>/` but with the `jt-` prefix.

- `<root>` = `documentation/jira-tasks`
- Template: [`documentation/jira-tasks/_template/log.md`](../../../documentation/jira-tasks/_template/log.md)
- Tracking table: [`documentation/jira-tasks/README.md`](../../../documentation/jira-tasks/README.md)

## Step 1 - Intake from Jira

Fetch the issue with the Atlassian MCP only (`getJiraIssue`, `searchJiraIssuesUsingJql`, `listJiraIssueComments`, `listJiraIssueChangelogs`, `executeRead`). Do not use `Script/get_jira_details.ps1` or call the Jira REST API with a personal token. Read Description, Comments, Attachments and linked issues.

`getJiraIssue` and JQL do not return `parent` or `issuelinks`. Derive them through MCP instead, and record how in the log:

- Parent: JQL `parent = <PARENT-KEY>` once the parent key is known; the parent key usually appears in the first description version in `listJiraIssueChangelogs`. Then `getJiraIssue` on the parent for its issue type.
- Issue links: JQL `issue in linkedIssues("<KEY>")`. An empty result means no links.

Log: requirement summary, expected vs actual, environment (UAT/Live), assignee, contradictions/missing information.

## Jira-specific rules

- Record the parent task (with its issue type: Story, Task, Bug, Epic) and related tasks (relates/blocks/is blocked by/duplicates, taken at Intake) in the "Thông tin task" (task info) section of the log. When creating a branch, writing a commit message, titling a PR or choosing a target branch (backport, hotfix), you must follow the [`git-conventions`](../git-conventions/SKILL.md) skill, using the Jira key. Exception: tasks whose description is labeled `FE` skip `git-conventions` entirely (`BE` follows it); read the `BE`/`FE` label at Intake.
- Do not change Jira (transition, comment) unless the user explicitly asks. If you do, log it with the result.
- Do not record PII from Jira comments or DB data in the log; mask or drop it.
- Step 5 (Verification): prefer reproducing the failure as described in the ticket (red) then green.
- Step 6 (Handover): state clearly what is unverified (UAT, DB...) and the owner of the next action.

## End of turn

Update the task's row in `documentation/jira-tasks/README.md`; the link in the chat reply is `documentation/jira-tasks/jt-<Repo>/<key>/log.md`.
