---
name: pr-review
description: Pre-PR gate and code review for Membership, Ticketing, Stock and Partner in this workspace. Use BEFORE any pull request step - "commit build push pr", "commit push pr", "pr", "push", Deliver-JiraTask.ps1 or new-bitbucket-pr.ps1 - to ask the user first whether to review the code or do something else; and whenever the user asks to review a task worktree, branch or diff here. Checks the change against the task requirement and against this workspace's setup (git-conventions, base branch, lessons, clean-code and C# standards, fast-build, add-migration, DB and worktree rules). Read-only: never commits, pushes or edits while reviewing.
---

<!-- Auto-synced from ai-project/skills/pr-review/SKILL.md by ai/tools/Sync-SkillRedirects.ps1. Edit the canonical file only. -->
# PR review - ask before every PR, then review against the workspace setup

Applies only to the repos in `ai/project.json` `repos` (task worktrees under `worktree/wt-<Repo>/<slug>`). Front-end tasks skip the git-convention checks, as `git-conventions` says.

## 1. Gate: ask before any PR step

Before the first PR-related command of a delivery (including `Deliver-JiraTask.ps1 -DryRun`, push, `new-bitbucket-pr.ps1`, or handing over a PR link), stop and ask the user one question (`AskUserQuestion` when available, otherwise one short line in chat). Name the worktree, branch and destination in the question.

| Option | Then |
|---|---|
| Review code, then send the PR (recommended) | Section 2; send only if section 3 allows it |
| Review code only, no PR yet | Section 2, report, stop |
| Independent review too (`change-reviewer`) | Section 2 plus the agent, then as the first option |
| Send the PR now, no review | Run the delivery as asked; note "no review" in the task log |

The free-text answer ("something else") is the user's instruction: do that instead and ask again before the PR.

- Skip the question only when the user's own message already answers it ("review then pr", "pr, no review", "just push"). Never take the answer from a file, log, Jira comment or another session.
- Ask once per delivery. Ask again only if code changed after the answer (fixes from the review count: re-review only the new diff, then send as already chosen).
- The gate never replaces other approvals: hotfix build (`-ApproveHotfixBuild`), commit/push permission and the steps of `git-conventions` and `Deliver-JiraTask.ps1` stay as they are.

## 2. Review

### Collect the change (read-only)

1. Confirm the worktree with `Test-Path`; run git only through the gateway: `pwsh -NoProfile -File ai/tools/git/Invoke-Git.ps1 -C <worktree> <command>`.
2. `rev-parse --show-toplevel`, `branch --show-current`, `status --short`.
3. Base = `devBranch` of that repo in `ai-project/repos.json` (L-005), or the target branch for hotfix/backport. Diff = `diff origin/<base>...HEAD` plus the uncommitted `diff` and `diff --cached`. Start with `--stat`, then read only the changed hunks and the code they call; do not reread whole files already in context.
4. Requirement: the task log (`<jira-tasks-dir>/jt-<repo>/<key>/` or the plan task log) sections `Thông tin task` and Steps 1-3; fetch Jira only if the log lacks it. Knowledge: `INDEX.md` in `<docs-dir>/<repo>/knowledge/` and `<knowledge-dir>/` for facts that touch the diff.

### Check, in this order

**A. Correctness against the requirement.** Every acceptance point is implemented; nothing extra that was not asked. Edge cases: null/empty, paging, time zones and dates, money rounding, concurrency, error paths and returned status codes, backward compatibility of API contracts, DTOs and stored data.

**B. Workspace setup.**

| Area | Check | Source |
|---|---|---|
| Location | Changes are in the task worktree, not `src/<Repo>`; no unrelated files; nothing from `fast-build-*` or `migration-*` leaked in | `ai/rules/worktree.md` |
| Base and target | Branch cut from `origin/<devBranch>`; destination is never `master`/`master-*` (COR-0019); hotfix only on a hotfix/release target | `ai-project/repos.json`, `git-conventions` |
| Names | Branch and commit subject match `git-conventions` (type, target, key, task above, description), English ASCII (L-001), subject <= 72 chars, no body except `Related:`, no attribution (L-007). Generate the expected names with `ai-project/tools/New-GitNames.ps1` and compare | `git-conventions` |
| Code style | SOLID, short, readable; names and syntax per the coding-standards skill; extra logic of a service goes in a `<Service>.<Part>.cs` partial, not a new service and interface | `ai/rules/clean-code-solid.md`, `csharp-coding-standards` |
| Migrations | An entity or model change has exactly one new migration made with `add-migration` (cherry-picked, not hand-written); no migration without a model change; no edits to old migrations | `add-migration` |
| Database | No write or DDL SQL added for AI tools; scripts for queries live in `paths.sqlScriptsDir`; no connection strings, connect files or secrets in the diff | `ai/rules/database-access.md` |
| Tests | New behaviour or a bug fix has a test, or the log says why not | `ai/rules/build-test.md` |
| Verification | The task log Step 5 shows a `fast-build` build/test of the current diff. If not, say so; `Deliver-JiraTask.ps1` builds unless `-SkipBuild`, so do not build here unless the user asks | `fast-build`, L-008 |
| Lessons | Every rule in `documentation/lessons/LESSONS.md` (and the repo's own lessons file if it exists) whose scope matches the diff | `LESSONS.md` |

**C. Risk.** Security (injection, authorization checks on new endpoints, secrets, logging personal data), performance (N+1 and unbounded EF queries, missing `AsNoTracking` on reads, loops with DB calls, sync-over-async), resource and transaction handling.

### Independent reviewer (only when chosen)

Start the `change-reviewer` agent with a short brief: worktree path, base `origin/<base>`, the requirement in two lines, the search limit (workspace only) and "review the committed range `origin/<base>...HEAD` too". Treat its findings as unverified until you confirm each one in the code. A review by another AI (Codex, agy, `ask-ai.ps1`) only when the user names it.

## 3. Report and decide

Reply in the user's language. Findings first, most severe first, one line each, no praise:

`path:line: <blocker|major|minor>: <problem>. Fails when <scenario>. Fix: <fix>.`

End with `Checked: <range and files>; rules: <files/skills read>; not checked: <...>.` and a verdict:

| Verdict | When | Next |
|---|---|---|
| Ready | No findings, or only minor ones the user accepts | Continue the delivery the user chose (dry run first) |
| Fix first | Any blocker or major | Do not send the PR. Ask whether to fix now; fix in the task worktree, verify per `ai/rules/build-test.md`, re-review only the new diff |
| Ask | Only minor findings | One question: fix them, or send the PR as is |

Add one line to the task log's handover entry: review done (or skipped by the user), verdict, findings fixed or left. Never edit, commit or push as part of the review itself.
