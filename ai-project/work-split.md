# Work split for plans 056, 073-077 (who does what)

Revised 2026-11-27 for plan 080. The two extra Claude accounts (`claude-agent`, `claude-work`) are gone (not logged in, subscription past due), so writing moves to the Codex pool and the interactive `claude` session keeps only dispatch, integration and the hard decisions. Machine-specific launch facts stay in `registry.local.json` (git-ignored); this file is the human-readable split, made from the phase tables of the five plans.

The orchestrator (the interactive `claude` session) only dispatches, reads `diff --stat`, test results and findings, and decides the next step; it writes no feature code. Writers run through `ai/tools/Invoke-AiWorker.ps1` in one worktree per task. Reviewers run through `ai/tools/ask-ai.ps1 -Target <name>` (or the gateway, `ai/rules/agent-usage.md`), taking the names in order from the matching route in `registry.local.json`; the orchestrator moves to the next name when a CLI answers with a rate-limit or quota error. At most 4 delegated agents run at once (`agent-usage.md`); one account may run 2 threads, each in its own worktree and sharing that account's quota.

## What the plans' dependencies say

- 056 Phases 2 (shared components) and 3 (identity, permissions) gate everything. 056 Phases 4-10 are separate pages that depend only on 2 and 3.
- 073 is the hub: 074 Phase 2 needs 073 Phases 0-1; 075 Phase 2 needs 073 Phase 2 (chat) and 056 Phases 9-10.
- 074 Phase 0 needs 056 Phases 4 and 11. 075 Phases 0-1 need only 056 Phases 2 and 3.
- 077 comes last; its Phase 2 (live acceptance on real services) is for the user, not for a CLI.
- 056's phase list shows a stray "Phase 16 - Kênh chat" row that belongs to 073 Phase 2; ignore it.

## Roles

| Target | Role | Used for |
|---|---|---|
| `claude` | orchestrator | dispatch, integration, final check, and the decisions the brief cannot settle |
| `codex`, `codex-work`, `codex-agent` | `implement`, one thread each (a second thread per account only when its quota allows) | every writing task below, one worktree per task |
| `agy` | `review` | independent read-only review of a Codex-written task (a different AI family from the writer) |
| `claude` (read-only call) | `review` fallback | second review of the shared components and of anything `agy` cannot judge |

> [!warning] Chưa kiểm chứng
> **Chưa kiểm:** Codex chưa từng viết các phase nặng (056 Phases 0-3, 073 Phases 0-2); lần chạy thử 2026-11-15 chỉ là một việc nhỏ. **Suy luận:** các phase nền tảng có rủi ro cao nhất, nên chạy thử một phase (pilot, plan 080 Phase 5) và đọc diff kỹ trước khi mở sóng 2.
>
> **Đã kiểm (pilot 2026-11-27, plan 080 Phase 5):** một việc T2 nhỏ (một file test 113 dòng, brief tự đủ) cho `codex-agent` qua `Invoke-AiWorkerBatch.ps1`: 150 giây, 8/10 kiểm tra qua ở lần đầu; hai lỗi nằm trong test do đối số theo vị trí. Codex không tự chạy được test (sandbox chặn tạo repo git phụ) nên phải để orchestrator chạy. `agy` review chỉ-đọc tìm đủ 5 lỗi (kể cả hai lỗi trên) nhưng mất 5 phút 21 giây và lần đầu thất bại vì cố chạy lệnh shell. Một vòng sửa nhỏ rồi 10/10. Chưa kiểm: phase nặng, việc sửa file có sẵn, việc nhiều file, token.
>
> **Đợt thử 2 (2026-11-27):** hai việc T2 song song, `codex-work` và `codex-agent` (mỗi tài khoản một việc), mỗi việc một file test mới, `-Commit` qua git gateway: 147 giây cả hai, hai commit đúng một file. Codex không chạy được test của mình (sandbox chặn `HttpListener` và tạo worktree). Khi tôi chạy: test gateway 10/10 ngay lần đầu; test worker 4/5, lỗi ở lần chạy là hai lỗi thật trong mã của tôi mà test bắt được (`error` là chuỗi rỗng thay vì null, độ dài prompt đo cả đoạn hướng dẫn thêm vào). Sau khi sửa mã: cả hai 100%. Chưa có `agy` review ở đợt này.

## Waves (each wave starts when the previous one is merged, built and tested)

| Wave | Task | Writer | Reviewer |
|---|---|---|---|
| 1 (serial) | 056 Phases 0-3 | `codex` | `agy`, then one `claude` read-only check of the shared components |
| 2 (max 4 at once) | 073 Phases 0-2 | `codex-agent` | `agy` |
| | 056 Phases 4, 5, 9, 10 | `codex-work` (thread 1) | `agy` |
| | 056 Phase 11 and 075 Phases 0-1 | `codex` (thread 2) | `agy` |
| | 056 Phases 6, 7, 8 (one after another) | `codex-agent` (thread 2) | `claude` read-only |
| 3 (parallel) | 074 Phases 0-2 (needs 056 Phases 4, 11 and 073 Phases 0-1) | `codex-agent` | `agy` |
| | 075 Phase 2, inbox (needs 073 Phase 2 and 056 Phases 9-10) | `codex-work` | `agy` |
| 4 | 077 Phase 0: a11y, mobile, performance, error states, CSP | `codex` | `agy` |
| | 077 Phase 1: docs, runbook, deploy config | `codex-work` | `claude` read-only |
| 5 (user) | 077 Phase 2: live acceptance | the user | - |

Why `agy` reviews Codex: the writers are all Codex, so a different AI family is the only independent check. Reviewing Codex with Codex is a fallback, not the default.

**Wave 2 is open under these conditions (decided 2026-11-27, after two pilots):**

1. Triage every phase first with `complexity-triage` (`Measure-Complexity.py`). Only T1 and T2 phases go to a writer; a T3 or T4 phase, or the shared parts of it, stay with the interactive session.
2. The brief is self-contained: files to read, the exact result, what not to touch, and a sample of the expected style.
3. Dispatch with `ai/tools/Invoke-AiWorkerBatch.ps1 -Commit`, at most 4 jobs, one worktree each; pick the route with `ai/tools/Get-AgentRoute.ps1 -Kind implement`.
4. The orchestrator runs the tests and the build (a Codex worker cannot: its sandbox blocks `HttpListener`, `git worktree add` and a second git repository), reads every `changed` list and diff, and has `agy` review read-only (brief it to use only its file-reading tool; allow 5 minutes).
5. Merge one branch at a time. Evidence so far is a handful of single-file T2 tasks, so the first real wave 2 phase is a trial: read its diff line by line before opening the next.

Wave 2 writers all register routes and menu entries: merge their branches one at a time and let the orchestrator resolve conflicts; if two writers need the same file, run them in order.

## Routes in `registry.local.json`

`implement` (codex, codex-work, codex-agent), `review` (agy, codex, claude). Writers are chosen by name in `Invoke-AiWorker.ps1 -Target`; review routes are lists of target names that the orchestrator walks, one call at a time.

## Limits

- Smoke test 2026-11-15 (one tiny task per worker, throwaway worktrees): `codex` wrote the file and ran `dotnet` (10.0.300) in 81 s but could not `git commit` (the sandbox cannot create the worktree's index lock outside its workspace), so the orchestrator must stage and commit Codex's work. Codex also changed the requested text slightly (added a period). Codex quality for writing in this repo is unmeasured: try one light step first (plan 080 Phase 5) and, if the result needs heavy fixing, give that kind of step to the interactive `claude` session.
- The three Codex accounts have their own quotas; with no daily limit set, a worker that hits a quota error stops half-done, so workers commit (or leave a clean diff) in small steps.
- Workers never push or merge; the user approves that.
- 058, 055, 010 and 042 are not done; screens that depend on their APIs must hide the missing source, not invent endpoints.
