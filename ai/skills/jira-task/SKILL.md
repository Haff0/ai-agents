---
name: jira-task
description: Use when the user gives a Jira key/link (such as ABC-123) or asks to read, research, analyze, fix or review a Jira ticket in this workspace. Contains only the Jira-specific parts (intake, Jira rules, log directory); the 6-step process and logging rules live in the `task-workflow` skill.
---

# Jira task - the task source is Jira

> Paths in angle brackets such as `<plans-dir>`, `<project>` and `<repo>` are project settings; resolve them from [ai/project.json](../../project.json).

**Follow [`task-workflow`](../task-workflow/SKILL.md)** for the shared six-step process and logging rules. This file covers Jira-specific intake, records, and handover details.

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

Create the log and, for code changes, the worktree in one call. Omit `-Branch`/`-Type` for read-only tasks. Use `-Type` + `-BranchDescription` (and optional parent/target/related fields) to generate Git names, or pass `-Branch` explicitly.

```
pwsh -NoProfile -File ai/tools/Start-JiraTask.ps1 -Key <KEY> -Repo <repo> -Title <title> -Request <one sentence> [-Type <type> -BranchDescription "<short english desc>" | -Branch <branch>]
```

Log (3-5 lines, do not paste the ticket): requirement in one sentence, expected vs actual, environment (UAT/Live), assignee, contradictions/missing information.

## Jira-specific rules

- Record the parent task (with its issue type: Story, Task, Bug, Epic) and related tasks (relates/blocks/is blocked by/duplicates, taken at Intake) in the "Thông tin task" (task info) section of the log. When creating a branch, writing a commit message, titling a PR or choosing a target branch (backport, hotfix), follow the project's git conventions (the `git-conventions` project skill under `projectSkillsDir` in `ai/project.json`, when the project has one), using the Jira key.
- The log directory (and any research/evidence files) lives under `<docs-dir>/`, so it is always written on `main` and committed and pushed to `origin/main` per `ai/rules/worktree.md`, even though the task's code changes live in a repo worktree. Never keep the log only in a code worktree or leave it unpushed.
- Do not change Jira (transition, comment) unless the user explicitly asks. If you do, log it with the result.
- Do not record PII from Jira comments or DB data in the log; mask or drop it.
- For client/environment bugs (live or pre-live): `git fetch` and inspect the deployed branch for that environment (for example `origin/master-<client>`) at Step 2 and record its SHA; never ask to query a live DB (workspace has no live DB access).
- Step 5 (Verification): prefer reproducing the failure as described in the ticket (red) then green.
- Step 6 (Handover): one entry; state what is unverified (UAT, DB...) and the owner of the next action.

## Keyword `jira agents`

If the user's request for a Jira task contains **`jira agents`**, the user has explicitly asked to do this task with agents. Use the delegation rules in `ai/rules/agent-usage.md` ("Quyền gọi" and the step table in `ai/agents/README.md`) for this task only. Without the keyword, do the task yourself. The keyword does not allow calling other AIs outside that table, and it does not allow the gateway unless the user names a combo.

## Optional: Paired Orchestrator mode (`Invoke-JiraOrchestrator.ps1`)

Use **only when the user explicitly requests** running the Jira task with the paired Planner + Fast Executor orchestrator (`ai/rules/agent-usage.md`), for example with the `jira agents` keyword plus a request for the orchestrator. Skip it for `Quick` / `Small` (T1) tasks where CLI startup overhead costs more than doing the edit directly.

1. Complete **Step 1 (Intake)** yourself first (`twg`/MCP + `Start-JiraTask.ps1`, filter out PII/secrets).
2. Run `Invoke-JiraOrchestrator.ps1` against the task worktree. Add `-UseFastBuild` (with optional `-TestProjects`) when the project has the `fast-build` skill so verification runs via `Deliver-JiraTask.ps1 -NoPush` instead of building inside the task worktree:
   ```
   pwsh -NoProfile -File ai/tools/Invoke-JiraOrchestrator.ps1 -Key <KEY> -Repo <repo> -Worktree <wt> -Summary "<clean requirement>" -Profile <profile> [-UseFastBuild] [-StopAfterPlan | -PlanFile <plan.md>] [-Acceptance auto|always] [-Helpers auto|always]
   ```
   To spend no Claude tokens (plan 082), pick `codex-vibe` (Codex planner, free vibe executor) or `codex-patch` (Codex planner, a text-only AI on the gateway writes a validated patch script, best for small edits in named files); `claude-vibe` keeps Claude for planning only. The default output is compact; `-Detail full` prints everything (also saved as `result.json`).
3. For ambiguous or high-risk tasks (Step 3 Proposal gate), pass `-StopAfterPlan`, review `planFile` with the user, then resume Steps 2-4 using the returned `resumeCommand` (`-PlanFile`).
4. Never trust the reply blindly: inspect the real `git diff` in `<wt>`, paste the returned `delegatedLogBlock` into `<task-dir>/log.md` alongside your own Step 4-6 findings, and finish with `Finish-Task.ps1`.
5. Live visibility: open the local runs dashboard (`pwsh -NoProfile -File ai/tools/runs-dashboard/scripts/Start-RunsDashboard.ps1`, served at `http://127.0.0.1:8766/`; it builds on first use, `-Stop` ends it) to inspect the 6-step Jira progress, parallel agents, `needsDecision` banners, live agent logs, and real-time Read/Search/Write/Invoke activity (`%LOCALAPPDATA%\AiKit\runs\<key>\`).

## End of milestone

Use `Finish-Task.ps1 -Source jira -Id <KEY> -Repo <repo> ...` as described in `task-workflow`. The log is `<jira-tasks-dir>/jt-<repo>/<key>/log.md`.
