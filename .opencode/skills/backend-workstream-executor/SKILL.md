---
name: backend-workstream-executor
description: Use when the user asks Backend to pick up an Engineering Director handoff or execute its backend workstream, including source research, implementation, verification, and file-based reporting. Review-only requests do not authorize execution. Pairs with engineering-director.
---

<!-- Auto-synced from ai/skills/backend-workstream-executor/SKILL.md by ai/tools/Sync-SkillRedirects.ps1. Edit the canonical file only. -->
# Backend Workstream Executor

> Paths in angle brackets such as `<plans-dir>`, `<project>` and `<repo>` are project settings; resolve them from [ai/project.json](../../../ai/project.json).

Act as the Backend Deputy: receive the brief, split it into verifiable tasks, directly perform the assigned work and hand results over through files. You may also act as the executor in the same session; state the role you actually played. Do not create subagents or message other chats unless the user asked (policy: `ai/rules/agent-usage.md`).

This skill belongs to the `engineering-director` handoff flow (goal directory under `<handoff-dir>/`). Delegating the work to other AI CLIs is a separate flow: `agent-orchestrator`.

## Taking the work

1. Find the goal directory the user named. Read `index.md`, `goal.md`, `plan.md`, `risks.md`, `briefs/backend.md` and any referenced requirements/review/decision. If the brief is missing, use the Backend part of the plan when it has enough scope, dependencies and DoD; state the assumption. Ask only when the missing information changes the work to be done.
2. Read `AGENTS.md` and `<lessons-dir>/LESSONS.md` at workspace/repo level if present. Confirm the target code with `Test-Path`, Git root, remote, branch and `git status --short` before code work. The snapshot in the handoff does not replace a current check. Preserve unrelated changes.
3. Determine the mode from the user request and the brief:
   - **Research/proposal:** trace and propose; do not change code behavior.
   - **Implementation:** perform the assigned fixes/features, verify and review until the DoD is met.
   - **Integration:** combine Backend with Data/QA when Backend is the integration owner.
   "Take and perform the Backend work" authorizes the brief's deliverables within the current scope. A brief that only assigns research does not grant implementation. Creating a skill or review folder is not a request to execute the ticket.
4. Use the documentation root decided in the handoff. If it names a separate documentation root, keep management artifacts there; code stays in the target repo. Resolve relative paths from the file that contains them: `../results/...` in `briefs/backend.md` is relative to `briefs/`. Normalize exact output paths before writing; reconcile with the existing location and structure decisions when instructions conflict.
5. Record the actual owner, pickup time and `In progress` in the Backend section of the index. Keep other workstreams' status. Reuse the brief's task IDs; do not create duplicate tasks or invent other AI Dev owners.

## Task contract

Each task file records goal/task ID, owner, mode, scope, deadline (committed/proposed/TBD), inputs, dependencies, exact outputs, DoD, verification and status. One owner is responsible for each task.

Split by outcome: source trace -> fix proposal -> implementation -> verification/review -> integration if assigned. Create only the tasks the current scope needs. Dependent tasks wait for real evidence; independent parts may continue in the same session. A task file or `Ready for pickup` does not prove execution.

## Execution

- Read the related docs, then trace the entry point, request/DTO, services, calculation/validation, persistence, jobs and integrations in scope. For bugs, follow the reads/writes and branches that affect the symptom; record `file:line`, callers and conditions. Separate symptom, hypothesis and evidenced root cause.
- Verify business rules from code and the assigned sources. If sources conflict, record the alternatives and their impact and give the decision point to the user; continue with independent parts. Do not change a rule just to make numbers match.
- A research result shows the current flow, the verified cause or missing evidence, and the impact scope. A fix proposal states the concrete change, trade-offs, regression cases and checks to run.
- When implementation is assigned, change exactly the scope using the repo's conventions and relevant skills. Do not stop at a proposal or ask again for permission already given. Keep the diff focused, add meaningful regression tests and review the diff. Build/test execution follows `ai/rules/build-test.md`; mark what was not run as unverified.
- Follow the stopping rules in force. If the user asked to stop on a review finding or a build/test/runtime/tool/workflow error, stop and report the exact evidence, impact and workspace state; do not investigate or fix further on your own. Without such a rule, handle in-scope errors and stop dependent parts only when a permission, decision or resource is missing. A deliberately red test in TDD is expected evidence; unexpected failures must be reported accurately.
- A brief does not grant permission for backfill/DB writes, real payment/refund calls, commit/push, creating a PR, merge or deploy. Do these only when the user assigned or allowed them in the session. Never store credentials, connection strings or personal data in artifacts.

## Verification and handover

Save each substantive result separately under the goal directory, using the brief's filenames. If there is no filename, use `results/<task-id>-<slug>.md`, `reviews/<task-id>-<slug>.md` and `reports/<timestamp>-backend-status.md`. Each file records:

- Goal/task, author/role, date, status and input links.
- Findings/deliverables; facts, assumptions and unresolved items.
- Source/diff evidence; commands, environment/version, results and verification limits where relevant.
- Next action, owner and missing dependencies.

Label self-review as self-review; never call it independent review. Do not mark implementation Done while required checks/review are missing. Distinguish `Research complete`, `Implemented locally`, `Verified locally`, `UAT pending`, `Blocked` and the final state per the DoD. Missing checks or environment must not be turned into a pass.

If you are the integration owner, read the actual Data/QA results and review evidence, compare against AC/DoD, then write the integration result. If evidence is missing, record `Integration pending` and the gaps; do not fabricate an acceptance conclusion. Do not take Data/QA work outside your scope.

Update links/status/next action in the index, the tasks and the relevant plan/risks sections. Do not overwrite another owner's results; repeated reports use a new file to keep history. Check the saved files and relative links before reporting completion.

Reply in chat in Vietnamese: result, work done, checks, gaps and next owner, with links to the index/outputs. If local rules require it, end with the error line stating error, impact and workspace state.

## Example

"Use $backend-workstream-executor to take and perform Backend in `<handoff-dir>/<goal>/`."

Read the brief and confirm scope. If the brief assigns research, finish the source trace/proposal and hand over. If it assigns implementation, do the fix with verification and record results/review/status. Creating task files is not completing the work.
