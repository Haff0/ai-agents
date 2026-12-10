---
name: jira-agents
description: Agent mode for a Jira task. Use only when the user's request for a Jira task contains the keyword `jira agents`, or the user explicitly asks to run the Jira task with the paired Planner + Executor orchestrator (`Invoke-JiraOrchestrator.ps1`). Without that, do the task yourself with `jira-task`.
---

<!-- Auto-synced from ai/skills/jira-agents/SKILL.md by ai/tools/Sync-SkillRedirects.ps1. Edit the canonical file only. -->
# Jira task in agent mode

> Paths in angle brackets such as `<plans-dir>`, `<project>` and `<repo>` are project settings; resolve them from [ai/project.json](../../../ai/project.json).

Adds to [`jira-task`](../../../ai/skills/jira-task/SKILL.md) and [`task-workflow`](../../../ai/skills/task-workflow/SKILL.md); everything there still applies.

## Keyword `jira agents` (routed by tier)

If the user's request for a Jira task contains **`jira agents`**, the user has explicitly asked to do this task with agents, for this task only. Permission limits (no AI outside the step table in `ai/agents/README.md`, no gateway unless the user names a combo, the "Cách giao" rules) are in `ai/rules/agent-usage.md`, "Quyền gọi".

### 1. Intake and triage (main AI)

1. Do **Step 1 (Intake)** yourself as in `jira-task` (`twg`/MCP + `Start-JiraTask.ps1`); drop PII and secrets before anything is sent to an agent.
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

## Paired Orchestrator mode (`Invoke-JiraOrchestrator.ps1`)

Use **only when the user explicitly requests** it, or as the T2-T3 route of `jira agents`. Skip it for `Quick` / `Small` (T1) tasks where CLI startup overhead costs more than doing the edit directly.

1. Complete **Step 1 (Intake)** yourself first (`twg`/MCP + `Start-JiraTask.ps1`, filter out PII/secrets).
2. Run `Invoke-JiraOrchestrator.ps1` against the task worktree. Add `-UseFastBuild` (with optional `-TestProjects`) when the project has the `fast-build` skill so verification runs via `Deliver-JiraTask.ps1 -NoPush` instead of building inside the task worktree:
   ```
   pwsh -NoProfile -File ai/tools/Invoke-JiraOrchestrator.ps1 -Key <KEY> -Repo <repo> -Worktree <wt> -Summary "<clean requirement>" -Profile <profile> [-UseFastBuild] [-StopAfterPlan | -PlanFile <plan.md>] [-Acceptance auto|always] [-Helpers auto|always]
   ```
   To spend no Claude tokens (plan 082), pick `codex-vibe` (Codex planner, free vibe executor) or `codex-patch` (Codex planner, a text-only AI on the gateway writes a validated patch script, best for small edits in named files); `claude-vibe` keeps Claude for planning only. The default output is compact; `-Detail full` prints everything (also saved as `result.json`).
3. For ambiguous or high-risk tasks (Step 3 Proposal gate), pass `-StopAfterPlan`, review `planFile` with the user, then resume Steps 2-4 using the returned `resumeCommand` (`-PlanFile`).
4. Never trust the reply blindly: inspect the real `git diff` in `<wt>`, paste the returned `delegatedLogBlock` into `<task-dir>/log.md` alongside your own Step 4-6 findings, and finish with `Finish-Task.ps1`.
5. Live visibility: open the local runs dashboard (`pwsh -NoProfile -File ai/tools/runs-dashboard/scripts/Start-RunsDashboard.ps1`, served at `http://127.0.0.1:8766/`; it builds on first use, `-Stop` ends it) to inspect the 6-step Jira progress, parallel agents, `needsDecision` banners, live agent logs, and real-time Read/Search/Write/Invoke activity (`%LOCALAPPDATA%\AiKit\runs\<key>\`).
