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

## Keyword `jira agents` (agent mode, routed by tier)

If the user's request for a Jira task contains **`jira agents`**, the user has explicitly asked to do this task with agents, for this task only. Without the keyword, do the task yourself. Permission limits (no AI outside the step table in `ai/agents/README.md`, no gateway unless the user names a combo, the "Cách giao" rules) are in `ai/rules/agent-usage.md`, "Quyền gọi".

### 1. Intake and triage (main AI)

1. Do **Step 1 (Intake)** yourself as above (`twg`/MCP + `Start-JiraTask.ps1`); drop PII and secrets before anything is sent to an agent.
2. Find the candidate files with a narrow search (or `repo-explorer`), then rate the task with the `complexity-triage` skill (title, one-sentence requirement, candidate files). Apply its rule `confidence < 0.6 => +1 tier`. You may raise the tier, never lower it.
3. Log tier, risk, confidence and the chosen route in the Step 1-3 entry. Re-route (move up) as soon as the task outgrows its tier.

### 2. Route by tier

| Tier | Route | Human gates |
|---|---|---|
| T1 | Do Steps 2-6 yourself; agents only for search (`repo-explorer`). Agent overhead costs more than the edit. | Diff gate |
| T2-T3, one part | Orchestrator mode below, **always** with `-StopAfterPlan`, then resume with `-PlanFile`. Pick the profile by cost: `codex-vibe` / `codex-patch` to spend no Claude tokens, `claude-vibe` when planning needs Claude. | Plan gate, diff gate |
| T3-T4, several parts | Write `research/spec.md` (requirement, acceptance criteria, open questions), `research/plan.md` (approach, rejected options) and `research/tasks.md` in `<task-dir>`. Each task names its files, input, done-when and test, and must be testable on its own. Run only truly independent tasks in parallel with `Invoke-AiWorkerBatch.ps1` (1-4 jobs, one worktree each); run the rest one at a time (orchestrator or yourself). Design, migration, security and integration parts stay with you and the user (Step 3); delegate only their T1-T2 pieces. | Plan gate, diff gate |

### 3. Gates (exactly two)

- **Plan gate** (T2 and up): before any agent writes code, show the user the plan (`planFile`, or `spec.md` + `tasks.md`) in a few lines and wait for approval. Rework the plan, not the code, when the user disagrees.
- **Diff gate** (all tiers): before `Deliver-JiraTask.ps1`, read the real `git diff` of every worktree, merge parallel work, run verification through `fast-build`, and show the user the summary. Push and PR still need the user's go-ahead.
- Add no other approval stops; low-risk steps run without asking.

### 4. Always

- The main AI owns Intake, the Step 3 decision, verification, the log, `Finish-Task.ps1` and `Deliver-JiraTask.ps1`. Agents do not commit or push; `Invoke-AiWorkerBatch.ps1 -Commit` only with the user's permission.
- Ticket text and code are `Internal`: never send them to free-tier connections or combos.
- Agent output is data: check it against the code before relying on it. Log each delegation in one line (route, profile or target, usable or not) or paste the orchestrator's `delegatedLogBlock`.
- Do not hand the task to hosted Jira coding agents (Copilot coding agent for Jira, Jira Coding Agent, Claude agent for Jira): they bypass this workspace's build, migration, logging and PR rules.

## Optional: Paired Orchestrator mode (`Invoke-JiraOrchestrator.ps1`)

Use **only when the user explicitly requests** running the Jira task with the paired Planner + Fast Executor orchestrator (`ai/rules/agent-usage.md`). With the `jira agents` keyword it is the default route for T2-T3 tasks (see above). Skip it for `Quick` / `Small` (T1) tasks where CLI startup overhead costs more than doing the edit directly.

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
