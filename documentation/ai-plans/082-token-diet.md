# Plan 082: Giảm token cho mọi quy trình AI agent (đo trước, cắt sau)

- **Trạng thái:** done (2026-12-06), chưa đo lại bằng lượt tương đương (Phase 9 còn mở, xem mục 9)
- **Chỗ lưu:** `documentation/ai-plans/`, nơi chứa plan của chính workspace AI (cùng [plan 080](080-agent-throughput.md) và [plan 081](081-orchestrator-runs-dashboard.md)). Là công cụ nội bộ nên không có overview cho khách hàng.
- **Phụ thuộc:** 067 (`ask-ai.ps1`), 080 (gateway, orchestrator, worker), 081 (`RunState.ps1`, dashboard). Liên quan: 047 (nhật ký shell audit).
- **Dự án chạm tới:** chỉ bộ công cụ chung của workspace: `ai/tools/`, `ai/agents/`, `ai/rules/`, `ai/skills/`, `ai-project/tools/Deliver-JiraTask.ps1`, `.claude/settings.json`, `AGENTS.md`, `CLAUDE.md`, `documentation/lessons/LESSONS.md`. Không chạm repo trong `src/`.

## 1. Mục tiêu

Giảm số token mà một lượt làm việc dài (plan hoặc task Jira) tiêu tốn, **mà không giảm chất lượng hay bỏ guard**. Đo được bằng số, không đoán: mọi phase sau Phase 0 phải so với baseline do `Get-TokenReport.ps1` tạo ra.

> [!important] Quyết định
> Đo trước, cắt sau. Không phase nào được đóng nếu không có số "trước/sau" từ cùng một công cụ đo. Ước tính tiết kiệm ở mục 5 chỉ là giả thuyết cho đến khi Phase 9 đo lại.

## 2. Phạm vi

### Trong phạm vi

Bảy nhóm lãng phí đã thấy trong lượt plan 081 (một phiên Claude desktop dài, số đo của người dùng):

| Nhóm | Số đo | Phase |
|---|---|---|
| Phiên chính | 215 lượt gọi model, 177k output, **67,1M cache-read**, 936k cache-write; ngữ cảnh nền ~73k mỗi lượt (công cụ hệ thống 31k, MCP 13,6k, system prompt 10,5k, danh sách skill 9,9k, CLAUDE.md và các file nạp kèm 7,8k) | 2, 3 |
| Lịch sử phiên | Trung bình ~312k token đọc từ cache mỗi lượt, tức ngữ cảnh nền chỉ là ~1/4; phần còn lại là lịch sử, chủ yếu output công cụ lớn (log test, diff, ảnh chụp) bị đọc lại ở mọi lượt sau | 7 |
| Subagent Sonnet | 667k token qua 5 lượt (31 đến 55 lần dùng công cụ, phần lớn là tìm mã); một lượt (72k) bỏ phí vì worktree cô lập cắt từ `origin/main` mà commit cần chưa được push | 8 |
| `root-git-pusher` | 8 lượt x ~19k = 153k, gần như toàn là chi phí khởi động cho việc commit và push máy móc | 1 |
| Worker Codex | Chưa đo: `Invoke-AiWorker.ps1` đã dùng `--json` nhưng chưa ghi `usage` của `turn.completed` vào audit | 0 |
| Lời gọi `claude -p` và `codex exec` | Mỗi lần khởi động nạp lại toàn bộ MCP, skill, CLAUDE.md; không có cờ nào giảm | 3, 4 |
| Orchestrator và script Jira | Nhiều lần khởi động CLI cho việc nhỏ; effort `high` cho mọi lượt planner | 5, 6 |

### Ngoài phạm vi

- Đổi model hay hạ chất lượng review (guard, acceptance, build/test vẫn chạy; chỉ đổi cách hiển thị và gọi).
- Cài API key hoặc dùng `claude --bare` (cần `ANTHROPIC_API_KEY`; máy này không có `.env`, đăng nhập bằng tài khoản).
- Sửa cấu hình cấp user (`~/.claude`, kết nối của Claude desktop): plan chỉ ghi hướng dẫn cho người dùng, không tự sửa (xem Phase 3).
- Đo token của Copilot, Cursor, agy (chưa cài hoặc không có số liệu).

## 3. Hiện trạng (đọc từ code ngày 2026-12-06)

- **Đo:** `ai/tools/Get-AiUsageReport.ps1:46-49` đã cộng `usage.totalTokens`, nhưng chỉ bản ghi gateway có trường đó. `ask-ai.ps1:374` đọc `result` của JSON do `claude --output-format json` trả rồi bỏ phần `usage` và chi phí. `Invoke-AiWorker.ps1:44-55` (`Write-WorkerAudit`) không có `usage`; `ai/tools/lib/CodexEvents.ps1:190-199` đã đọc `usage` của `turn.completed` nhưng chỉ in thành chữ vào live log. Không có công cụ nào đọc transcript phiên Claude hay subagent.
- **Ngữ cảnh luôn nạp:** `CLAUDE.md:5,7,9` nạp `AGENTS.md` (7.958 byte), `ai/rules/workspace-conventions.md` (6.372) và `LESSONS.md` (1.683), tổng ~17 KB. Trùng lặp: mục "Workspace root Git repo" (`AGENTS.md:13-19`) và mục "Git của repo gốc" (`workspace-conventions.md:48-52`); các dòng "Ngôn ngữ", "Commit và PR", "Worktree" nói lại `AGENTS.md`/`L-001`. Hook không bơm chữ vào ngữ cảnh model: `ai/hooks/auto-scripts-hook.py:30` (có `additionalContext`) chưa đăng ký (`ai/README.md:35`), các hook còn lại chỉ trả `systemMessage` (`pre-tool-hook.ps1:59-82`).
- **Cấu hình Claude của workspace:** `.claude/settings.json` chỉ có `permissions.deny` và hook; không có `enabledPlugins`, `env` hay cấu hình MCP, nên mọi connector và plugin của tài khoản (Google Drive/Sheets/Docs, Claude Docs, Atlassian, computer-use, Chrome, neon, `engineering:*`) đều nạp dù workspace không dùng. 18 skill workspace có mô tả dài 155 đến 1.048 ký tự (`tutor` dài nhất).
- **`root-git-pusher`:** nguồn `ai/agents/root-git-pusher.md` (8 bước toàn là lệnh `Invoke-Git.ps1`), sinh ra 5 bản (`.claude`, `.codex`, `.cursor`, `.github`, `.opencode`); được nhắc ở `AGENTS.md:16,19,23,29`, `ai/README.md:37`, `ai/agents/README.md:50`, `ai/rules/agent-usage.md:10`, `ai-project/kit-notes.md:37`, `ai/skills/task-workflow/SKILL.md:73`.
- **Cờ CLI:** `ask-ai.ps1:329-336` chỉ thêm `--model`/`--effort`; registry (`ai/agents/registry.json`, mục `claude`, `codex`) không có cờ giảm tải. `Invoke-AiWorker.ps1:100` (codex) và `:120` (claude) cũng không. Đã kiểm `claude --help` ngày 2026-12-06: có `--strict-mcp-config`, `--disable-slash-commands`, `--no-session-persistence`, `--exclude-dynamic-system-prompt-sections`, `--append-system-prompt`; `codex exec --help` (0.169.0): có `--ephemeral`, `-c key=value`, `--json`.
- **Orchestrator:** prompt đã có trần ký tự (`ai/tools/lib/Orchestrator.ps1:122-246`, 600 đến 4.000 ký tự mỗi mục), nên phần lãng phí không nằm ở độ dài prompt mà ở **số lần khởi động CLI** (helper, plan, executor, verify, acceptance, re-plan) và effort: `orchestrator-profiles.json` đặt planner `high` cho cả plan, re-plan và nghiệm thu. `Get-WorktreeSnapshot` (`Invoke-AiOrchestrator.ps1:196-205`) chạy `git diff HEAD` đầy đủ chỉ để cắt còn 1.200 ký tự. `Invoke-VerifyCommand` giữ 3.000 ký tự đầu của log (`Orchestrator.ps1:320`), không ưu tiên đuôi và test lỗi; `failureReason` lại nhét nguyên `$ver.output` (`Invoke-AiOrchestrator.ps1:~443`).
- **Script Jira:** `Invoke-JiraOrchestrator.ps1:243-270` in một JSON lớn (cả `steps`, `planner`, `executor`, `changed`, `delegatedLogBlock` lặp lại ý) cho AI chính đọc. `Deliver-JiraTask.ps1:131-141` (`Get-DotnetSummary`) đã tóm tắt log build/test: đây là mẫu để tái dùng, hiện chỉ nằm trong một script.
- **Hướng dẫn:** `ai/skills/agent-orchestrator/SKILL.md` (15 KB) và `ai/rules/agent-usage.md` (15 KB) chưa nói về brief có `path:line`, effort mặc định theo tier, kiểm tra push trước khi mở worktree cô lập, hay tóm tắt output.

## 4. Thiết kế

```
ai/tools/Get-TokenReport.ps1          báo cáo token (Claude transcript + subagent + audit ask-ai/worker/gateway)
ai/tools/lib/TokenUsage.ps1           đọc usage từ transcript, từ JSON của claude/codex
ai/tools/Publish-RootRepo.ps1         thay root-git-pusher (qua Invoke-Git.ps1)
ai/tools/Invoke-Quiet.ps1             chạy lệnh, ghi log đầy đủ ra file, in đuôi và tóm tắt lỗi
ai/tools/lib/QuietOutput.ps1          Get-DotnetSummary chuyển từ Deliver-JiraTask, dùng chung
ai/tools/Test-IsolationReady.ps1      kiểm commit cần có đã nằm trên origin/main chưa
```

- **Một nguồn số liệu:** tất cả chảy vào cùng thư mục audit (`AI_SHELL_AUDIT_DIR`, mặc định `%LOCALAPPDATA%\AiKit\audit`) bằng bản ghi `cross-ai-call` có thêm `usage: { inputTokens, cachedInputTokens, outputTokens, totalTokens, costUsd }` (cùng tên trường với bản ghi gateway để `Get-AiUsageReport.ps1` đọc được ngay).
- **Transcript Claude:** `Get-TokenReport.ps1` đọc file `*.jsonl` của phiên (thư mục dự án dưới `%USERPROFILE%\.claude\projects\`) và thư mục subagent của phiên đó, cộng `usage` theo model call, tách `cache_read`, `cache_creation`, `output`, và in bảng theo phiên, theo subagent, theo công cụ có output lớn nhất. Định dạng transcript phải đọc từ file thật ở đầu Phase 0, không đoán.
- **Nguyên tắc cắt:** cờ giảm tải là **dữ liệu trong registry** (`leanFlags`), không rải trong mã; mọi cờ mới phải kiểm bằng `--help` của đúng phiên bản CLI và ghi `helpChecked`.

## 5. Phase

Quy ước: "Song song" nghĩa là tập file không giao với phase khác trong cùng nhóm, có thể giao cho worker riêng. Ước tính tiết kiệm là **giả thuyết** tính từ số đo của plan 081.

| Nhóm | Phase | Phụ thuộc |
|---|---|---|
| A (làm trước) | 0 | không |
| B (song song được với nhau) | 1, 3, 4, 5, 6, 7 | 0 |
| C (sau B) | 2 (sau 1), 8 (sau 1) | 1 |
| D (cuối) | 9 | tất cả |

### Phase 0 — Đo và baseline (độ phức tạp 3)

- **File:** `ai/tools/Get-TokenReport.ps1` (mới), `ai/tools/lib/TokenUsage.ps1` (mới), `ai/tools/ask-ai.ps1` (giữ `usage` và `total_cost_usd` từ JSON của claude, `:374`; ghi vào bản ghi audit), `ai/tools/Invoke-AiWorker.ps1` (nhận `usage` của codex từ trạng thái `CodexEvents`, thêm vào `Write-WorkerAudit` `:44`), `ai/tools/lib/CodexEvents.ps1` (lộ `usage` ra `State`), `ai/tools/Get-AiUsageReport.ps1` (cột token cho cả `ask-ai` và `worker`), `ai/tools/tests/Test-TokenReport.ps1` (mới), `ai/tools/tests/fixtures/` (transcript và JSON mẫu).
- Worker claude hiện chạy `-p` không có `--output-format json` nên không có `usage`: chuyển sang `--output-format json` chỉ khi bóc được `result` an toàn, nếu không ghi `usage = null` (không đổi hành vi trả lời).
- **Kiểm chứng:** `pwsh -NoProfile -File ai/tools/tests/Test-TokenReport.ps1` (mới, không dùng Pester): fixture transcript 3 lượt cho tổng đúng; fixture `turn.completed` cho `usage` đúng trong bản ghi audit; `Test-AskAi.ps1`, `Test-AiWorkerAudit.ps1`, `Test-CodexEvents.ps1`, `Test-AiUsageReport.ps1` vẫn đạt. Chạy `Get-TokenReport.ps1` lên phiên plan 081 và lưu bảng baseline vào mục 9 của plan này.
- **Tiết kiệm:** 0 trực tiếp; là điều kiện để đo mọi phase sau.

### Phase 1 — Thay `root-git-pusher` bằng script (độ phức tạp 2, song song với 3 đến 7)

- **File:** `ai/tools/Publish-RootRepo.ps1` (mới), `ai/tools/tests/Test-PublishRootRepo.ps1` (mới), `ai/agents/root-git-pusher.md` (xóa; xóa 5 bản sinh bằng `Sync-Agents.ps1`), `AGENTS.md` (`:16,19,23,29`), `ai/agents/README.md` (`:50`), `ai/rules/agent-usage.md` (`:10`), `ai/README.md` (`:37`), `ai/skills/task-workflow/SKILL.md` (`:73`), `ai-project/kit-notes.md` (`:37`).
- Script làm đúng 8 bước của agent hiện tại qua `ai/tools/git/Invoke-Git.ps1`: kiểm `rev-parse --show-toplevel`, trạng thái rỗng thì dừng, phải ở `main`, chặn file giống bí mật, `add -A`, commit một dòng (tối đa 72 ký tự, không attribution, không body), `pull --rebase`, `push` (không `--force`, không `--no-verify`), kiểm `log -1 --format=%B`. In đúng một dòng JSON. Tham số `-Message` (AI chính truyền, mặc định sinh từ `diff --cached --stat`) và `-DryRun`.
- `AGENTS.md`: bước cuối của lượt chạy `Publish-RootRepo.ps1` thay cho việc mở agent; ngoại lệ "không tự push repo gốc" mở rộng cho script này. Dòng báo kết quả ngắn gọn thay `Subagent "root-git-pusher" done`.

> [!question] Câu hỏi mở
> Quyền thường trực người dùng đã cho là cho **agent** `root-git-pusher`. Cần người dùng xác nhận quyền đó áp dụng cho script `Publish-RootRepo.ps1` (cùng hành vi, cùng giới hạn `main`).

- **Kiểm chứng:** `Test-PublishRootRepo.ps1` dựng repo tạm có remote cục bộ: không thay đổi thì in "nothing to push"; ở nhánh khác thì dừng; có `.env` thì dừng; thay đổi hợp lệ thì commit một dòng không attribution và push; xung đột rebase thì `rebase --abort` và dừng. `Test-AgentConfigDrift.ps1`, `Test-AiSetup.ps1`, `Test-GitGuard.ps1` vẫn đạt.
- **Tiết kiệm:** ~19k mỗi lần commit, 153k trong lượt plan 081 (8 lần), gần như hết.

### Phase 2 — Cắt ngữ cảnh luôn nạp (độ phức tạp 2; sau Phase 1 vì cùng sửa `AGENTS.md`)

- **File:** `CLAUDE.md`, `AGENTS.md`, `ai/rules/workspace-conventions.md`, `documentation/lessons/LESSONS.md`, `ai/skills/tutor/SKILL.md` (mô tả 1.048 ký tự), `ai/tools/tests/Test-AiSetup.ps1` (thêm kiểm trần kích thước).
- Gộp mục "Workspace root Git repo" thành vài dòng (chi tiết chuyển sang `ai/rules/` và chỉ đọc khi sửa file của repo gốc); xóa mục "Git của repo gốc" trùng và các dòng nhắc lại `AGENTS.md`/`L-001`; mô tả skill tối đa ~250 ký tự. Giữ nguyên mọi quy tắc, chỉ bỏ chỗ lặp (không đổi nghĩa; `AGENTS.md` thắng khi mâu thuẫn).
- Đặt trần: tổng byte của ba file nạp kèm không vượt giá trị chốt sau khi đo (`Test-AiSetup.ps1` báo lỗi khi vượt).
- **Kiểm chứng:** `Test-AiSetup.ps1`, `Test-KitPortability.ps1`, `Test-AgentConfigDrift.ps1` đạt; so byte trước/sau; đọc lại bằng tay từng quy tắc bị gộp, không mất điều nào (danh sách đối chiếu ghi vào nhật ký).
- **Tiết kiệm:** mục tiêu giảm 35 đến 40% của ~17 KB, khoảng 2k token mỗi lượt, ~0,4M cache-read trong lượt 215 lần gọi. Nhỏ nhưng nhân với mọi lượt gọi của mọi phiên.

### Phase 3 — Tắt MCP và plugin không dùng ở cấp workspace (độ phức tạp 2, song song)

- **File:** `.claude/settings.json`, `ai/tools/tests/Test-ClaudeSettings.ps1` (mới), `ai-project/token-diet.md` (mới, hướng dẫn cho người dùng).
- Phần workspace sở hữu: thêm `enabledPlugins` đặt `false` cho plugin không dùng ở đây (neon, `engineering`) và `env` để tắt connector kiểu claude.ai nếu phiên bản Claude Code đang dùng hỗ trợ (tên biến phải xác nhận bằng tài liệu hoặc thử, ghi vào `helpChecked`). Skill của workspace giữ nguyên.
- Phần của người dùng (plan chỉ hướng dẫn, không sửa): tắt connector cấp tài khoản trong Claude desktop (Google Drive/Sheets/Docs, Claude Docs, Atlassian, computer-use, Chrome) hoặc bật theo từng phiên khi cần; chỉ bật Atlassian khi làm task Jira.

> [!warning] Cảnh báo
> `.claude/settings.json` được commit và dùng chung: không tắt plugin mà quy trình Jira cần (Atlassian MCP của `jira-task`). Danh sách tắt phải do người dùng duyệt trước khi sửa.

- **Kiểm chứng:** `Test-ClaudeSettings.ps1` đọc JSON hợp lệ và không tắt thứ nằm trong danh sách "bắt buộc" (Atlassian khi có Jira); đo bằng `Get-TokenReport.ps1`: `cache_creation` của lượt đầu tiên trong một phiên mới giảm so với baseline.
- **Tiết kiệm:** MCP 13,6k và một phần danh sách skill 9,9k, tức 15 đến 20k mỗi lượt gọi, ~3 đến 4M cache-read (5 đến 6%) trong lượt 215 lần, cộng cùng mức cho mỗi tiến trình `claude -p` (Phase 4).

### Phase 4 — Cờ gọn cho từng họ CLI (độ phức tạp 3; sau Phase 0 vì cùng sửa `ask-ai.ps1` và worker)

- **File:** `ai/agents/registry.json` (trường `leanFlags` theo agent), `ai/agents/registry.schema.json`, `ai/tools/ask-ai.ps1` (`:329-336`), `ai/tools/Invoke-AiWorker.ps1` (`:100`, `:120`), `ai/tools/tests/Test-AskAi.ps1`, `ai/tools/tests/Test-AiWorkerAudit.ps1`.
- `claude -p` chỉ-đọc (planner, helper, reviewer): `--strict-mcp-config --disable-slash-commands --no-session-persistence --exclude-dynamic-system-prompt-sections` và `--append-system-prompt` ngắn nêu "trả lời ngắn, `file:dòng`, không lặp lại đề". Worker claude: cùng bộ cờ trừ `--no-session-persistence` (giữ để `/resume`, theo chú thích `Invoke-AiWorker.ps1:117`).
- `codex exec`: `--ephemeral` cho lời gọi chỉ-đọc, tắt MCP server qua `-c` nếu `codex` 0.169 hỗ trợ khóa đó (xác nhận bằng `codex exec --help` và thử `-DryRun`); `model_reasoning_effort` mặc định theo tier (T1 `low`, T2 `medium`, T3-T4 `high`).
- Mặc định `-Effort` theo tier lấy từ registry khi người gọi không truyền.
- **Kiểm chứng:** `Test-AskAi.ps1` và `Test-AiWorkerAudit.ps1` với CLI giả kiểm dòng lệnh dựng ra có/không có từng cờ; `Invoke-AiWorker.ps1 -DryRun` in đúng `args`; một lời gọi `ask-ai.ps1 -Target claude` thật với prompt "OK" cho `usage` thấp hơn baseline (ghi bằng Phase 0).
- **Tiết kiệm:** ~15 đến 25k token đầu vào mỗi lần khởi động `claude -p` (MCP, skill, hook không cần).

### Phase 5 — Orchestrator ăn kiêng (độ phức tạp 3, song song)

- **File:** `ai/tools/Invoke-AiOrchestrator.ps1`, `ai/tools/lib/Orchestrator.ps1`, `ai/agents/orchestrator-profiles.json`, `ai/agents/orchestrator-profiles.schema.json`, `ai/tools/tests/Test-AiOrchestrator.ps1`.
- `Get-WorktreeSnapshot` (`:196-205`): dùng `git diff --stat` và `git diff -U0` giới hạn, không lấy toàn bộ diff.
- `Invoke-VerifyCommand` (`Orchestrator.ps1:320`) giữ **đuôi** và các dòng test lỗi (dùng `QuietOutput.ps1` của Phase 7 hoặc bản sao tối thiểu), không giữ 3.000 ký tự đầu; `failureReason` dùng bản đã tóm tắt, không nhét nguyên `$ver.output`.
- Effort theo vai: profile thêm `effortByPhase` (plan `high`, re-plan `medium`, nghiệm thu `low`); mặc định giữ giá trị cũ cho profile cũ.
- Bỏ qua helper khi brief ngắn hoặc chỉ một file; nghiệm thu `acceptance: auto` (bỏ qua khi verify đạt và diff nhỏ: tối đa 3 file, 60 dòng; có thể đặt `always`).

> [!question] Câu hỏi mở
> Có cho phép `acceptance: auto` bỏ qua nghiệm thu bằng planner khi verify đạt và diff nhỏ không? Đây là đánh đổi chất lượng lấy token; mặc định đề xuất `auto`, người dùng quyết.

- **Kiểm chứng:** `Test-AiOrchestrator.ps1` với CLI giả đếm số lần khởi động: việc nhỏ chạy 2 lần (plan, executor) thay vì 4 hoặc 5; mọi prompt dưới trần; log verify 5.000 dòng cho prompt tiếp theo dưới trần và có tên test lỗi; `-DryRun` và `-StopAfterPlan` không đổi hành vi.
- **Tiết kiệm:** 2 đến 3 lần khởi động CLI mỗi lượt orchestrator việc nhỏ (~40k mỗi lần với Phase 4 chưa áp dụng), và effort thấp hơn cho re-plan/nghiệm thu.

### Phase 6 — Script Jira ăn kiêng (độ phức tạp 2, song song)

- **File:** `ai/tools/Invoke-JiraOrchestrator.ps1` (`:76-110` brief, `:243-270` output), `ai/tools/Start-JiraTask.ps1`, `ai/tools/Finish-Task.ps1`, `ai/skills/jira-task/SKILL.md` (6,3 KB), `ai/tools/tests/Test-JiraOrchestrator.ps1`.
- `Invoke-JiraOrchestrator.ps1`: JSON mặc định gọn (trạng thái, plan file, diff stat, số lần khởi động, đường dẫn), phần `steps`, `planner`, `executor` ghi vào `artifactsDir\result.json` và chỉ in khi có `-Detail full`; `delegatedLogBlock` giữ làm nguồn duy nhất cho nhật ký.
- Brief: chuyển 4 đến 6 dòng "Mandatory workspace rules" (`:88-97`) thành một dòng tham chiếu cố định khi planner đã nạp cùng quy tắc, hoặc nén câu chữ; đo ký tự trước và sau.
- `jira-task/SKILL.md`: cắt phần lặp với `task-workflow` (đọc kèm mỗi task); `Start-JiraTask.ps1` và `Finish-Task.ps1` giữ JSON một dòng như hiện nay (đã gọn).
- **Kiểm chứng:** `Test-JiraOrchestrator.ps1` đạt, thêm ca đo độ dài output mặc định (tối đa số ký tự đã chốt); `-DryRun` không đổi.
- **Tiết kiệm:** ~1 đến 3k token mỗi lượt Jira, cộng ~1k mỗi task cho skill ngắn hơn; nhỏ, độ rủi ro thấp.

### Phase 7 — Output build/test gọn và quy tắc chống phình ngữ cảnh (độ phức tạp 3, song song)

- **File:** `ai/tools/Invoke-Quiet.ps1` (mới), `ai/tools/lib/QuietOutput.ps1` (mới; `Get-DotnetSummary` chuyển từ `ai-project/tools/Deliver-JiraTask.ps1:131-141`), `ai-project/tools/Deliver-JiraTask.ps1`, `ai/rules/build-test.md`, `ai/tools/tests/Test-QuietOutput.ps1` (mới).
- `Invoke-Quiet.ps1 -Command ... [-Tail 30]`: chạy lệnh, ghi toàn bộ log vào file tạm, in một JSON gồm `exitCode`, đường dẫn log, `summary` (dòng lỗi, test lỗi kèm vài dòng thông báo, dòng tổng kết) và `tail`; giữ nguyên exit code. Không thay `fast-build` hay hook build-guard; chỉ là cách in kết quả.
- `build-test.md`: quy tắc "không đưa log đầy đủ, diff đầy đủ hay ảnh chụp vào ngữ cảnh; chạy qua `Invoke-Quiet.ps1`, đọc `summary`, mở file log chỉ để xem dòng cụ thể bằng `Grep`/`Read` có `offset`/`limit`"; với ảnh chụp, ưu tiên `get_page_text`/`read_page` khi chỉ cần chữ.
- **Kiểm chứng:** `Test-QuietOutput.ps1`: log mẫu 5.000 dòng cho output tối đa ~40 dòng, có tên test lỗi, exit code giữ nguyên; `Deliver-JiraTask.ps1 -DryRun` và các test của nó vẫn đạt (tóm tắt build/test không đổi so với trước).
- **Tiết kiệm:** phần lớn nhất nếu thói quen đổi: một log 20k token nằm lại 100 lượt sau tốn ~2M cache-read. Đây là nhóm có tiềm năng cao nhất vì lịch sử là ~3/4 của 67,1M.

### Phase 8 — Quy tắc giao việc cho subagent (độ phức tạp 2; sau Phase 1 vì cùng sửa `agent-usage.md`)

- **File:** `ai/skills/agent-orchestrator/SKILL.md` (mô tả 503 ký tự; 15 KB), `ai/rules/agent-usage.md`, `ai/agents/README.md`, `ai/tools/Test-IsolationReady.ps1` (mới), `ai/tools/tests/Test-IsolationReady.ps1` (mới).
- Quy tắc brief: nêu sẵn `path:line` của chỗ cần sửa hoặc đọc (không để subagent tự khám phá 30 đến 50 lần); đầu vào và tiêu chí xong rõ ràng; nói trước định dạng kết quả ngắn ("tối đa 15 dòng, `file:dòng`"); effort mặc định `medium`, `high` chỉ khi brief nêu lý do.
- `Test-IsolationReady.ps1 -Commit <sha>` (qua `Invoke-Git.ps1`, `merge-base --is-ancestor`): trước khi mở worktree cô lập (cắt từ `origin/main`) kiểm commit cần có đã nằm trên `origin/main`; chưa thì in lệnh push cần chạy và dừng, tránh lượt bỏ phí 72k đã thấy.
- Quy tắc xử lý kết quả: tóm tắt output của agent vào log task thay vì dán lại; không yêu cầu agent dán file hoặc diff nguyên văn.
- **Kiểm chứng:** `Test-IsolationReady.ps1` với repo tạm có remote cục bộ: commit đã push thì exit 0, chưa push thì exit 1 kèm lệnh gợi ý; `Test-AiSetup.ps1`, `Test-KitPortability.ps1` đạt.
- **Tiết kiệm:** tránh 72k mỗi lần quên push; mục tiêu giảm ~30% trong 667k của subagent (~200k) nhờ brief có `path:line` và effort vừa phải.

### Phase 10 — Vibe làm worker sửa code (độ phức tạp 2; sau Phase 4 vì cùng sửa registry và worker)

- **File:** `ai/agents/registry.json` (agent `vibe`), `ai/agents/registry.schema.json` nếu cần, `ai/tools/Invoke-AiWorker.ps1` (họ `vibe`), `ai/tools/tests/Test-AiWorkerAudit.ps1`, `ai/tools/agent-gateway/gateway.example.json` (chú thích mức `Internal` cho vibe).
- Lệnh: `vibe --workdir <worktree> --prompt-file <brief> --approval-policy accept-edits --output json --max-tokens <trần theo tier> --output-dir <artifacts>`; usage và chi phí lấy từ `export.json`; giữ quy tắc worktree, audit và `AI_CALL_DEPTH` như các họ khác.
- Người dùng cho phép (2026-12-06) gửi dữ liệu `Internal` sang vibe: `gateway.json` cục bộ đã đặt `MaxSensitivity: Internal` cho vibe.
- **Kiểm chứng:** test với CLI giả: dòng lệnh đúng, usage đọc từ `export.json` mẫu; `-DryRun`; một lượt thật nhỏ trong worktree tạm.

### Phase 11 — AI chỉ-chữ sửa code bằng script vá (độ phức tạp 4, song song với B)

- **File:** `ai/tools/Invoke-ScriptPatch.ps1` (mới), `ai/tools/lib/ScriptPatch.ps1` (mới), `ai/tools/tests/Test-ScriptPatch.ps1` (mới), `ai/tools/tests/fixtures/script-patch/` (mới).
- Luồng: dựng prompt (task + nội dung các file được chỉ định, có số dòng, có trần) gửi qua gateway (`-Combo`) hoặc `ask-ai.ps1` (`-Target`); yêu cầu AI trả **một** khối `powershell` chỉ dùng các hàm vá được cung cấp (`Set-PatchFile`, `Edit-PatchFile -Old -New` thay thế duy nhất, `New-PatchFile`, `Remove-PatchFile`), đường dẫn tương đối; lưu thành `patch-NN.ps1` trong thư mục artifacts.
- Kiểm an toàn trước khi chạy bằng AST của PowerShell: chỉ cho lệnh trong danh sách, đối số là chuỗi hằng (kể cả here-string), cấm `Invoke-Expression`, `&`, gọi .NET, biến môi trường, mạng, git; mọi đường dẫn phải nằm trong worktree của task. Chạy trong tiến trình `pwsh -NoProfile` riêng, thư mục làm việc là worktree.
- Sau khi chạy: in `diff --stat` qua `Invoke-Git.ps1`; `Edit-PatchFile` không khớp thì báo lỗi kèm đoạn gần nhất và gửi lại AI để sửa script (tối đa 2 lần); ghi audit có `usage` nếu có.
- **Kiểm chứng:** `Test-ScriptPatch.ps1` với câu trả lời mẫu (`-AnswerFile`): script hợp lệ sửa đúng file; lệnh cấm bị từ chối trước khi chạy; đường dẫn thoát khỏi worktree bị từ chối; `Edit-PatchFile` không khớp báo lỗi rõ.

### Phase 9 — Đo lại và đóng (độ phức tạp 1; sau mọi phase)

- **File:** `documentation/ai-plans/082-token-diet.md` (bảng sau), `documentation/ai-plans/README.md`.
- Chạy `Get-TokenReport.ps1` lên một lượt tương đương (một phase của plan khác, cùng loại việc) và so với baseline Phase 0; ghi số thật cạnh số ước tính, phase nào không đạt thì ghi lý do hoặc hoàn tác.
- **Kiểm chứng:** bảng "trước/sau" theo từng nhóm ở mục 1; mọi test liệt kê ở các phase đạt; `Test-KitPortability.ps1` không phát hiện mới.

## 6. Tiêu chí hoàn thành

- [x] `Get-TokenReport.ps1` báo token theo phiên Claude, theo subagent và theo lời gọi `ask-ai`/worker/gateway (gồm Codex), có baseline lưu trong plan.
- [x] `Publish-RootRepo.ps1` thay `root-git-pusher`; không còn nhắc agent cũ trong `AGENTS.md`, rule, README; 5 bản sinh đã xóa.
- [x] Ba file nạp kèm giảm kích thước theo trần đã chốt (14.500 byte), không mất quy tắc nào. Chỉ giảm ~18% thay vì 35 đến 40%: phần còn lại đều là quy tắc riêng.
- [x] `.claude/settings.json` không nạp plugin không dùng; hướng dẫn cho phần cấp user nằm ở `ai-project/token-diet.md`.
- [x] Lời gọi `claude -p` và `codex exec` chỉ-đọc dùng cờ gọn từ registry, có test.
- [x] Orchestrator việc nhỏ chạy tối đa 2 lần khởi động; log verify vào prompt chỉ còn tóm tắt.
- [x] Output script Jira mặc định gọn; log build/test không đi vào ngữ cảnh nguyên văn.
- [x] Quy tắc brief `path:line` và `Test-IsolationReady.ps1` có trong skill, rule và test.
- [x] Vibe là worker sửa code đã chạy thật; AI chỉ-chữ sửa code qua `Invoke-ScriptPatch.ps1` đã chạy thật qua gateway.
- [ ] Số "trước/sau" của Phase 9 ghi vào plan; guard, build-test và nghiệm thu không bị bỏ.

## 7. Rủi ro

| Rủi ro | Mức | Giảm thiểu |
|---|---|---|
| Cắt quy tắc làm AI vi phạm quy trình (L-001, git gateway, worktree) | Cao | Phase 2 chỉ bỏ chỗ lặp, đối chiếu từng quy tắc; `AGENTS.md` thắng khi mâu thuẫn; giữ `Test-AiSetup.ps1` |
| Tắt plugin hoặc MCP mà một quy trình cần (Atlassian cho Jira) | Cao | Danh sách tắt do người dùng duyệt; `Test-ClaudeSettings.ps1` có danh sách "bắt buộc"; hướng dẫn bật theo phiên |
| Cờ CLI mới làm lời gọi hỏng hoặc đổi hành vi giữa các phiên bản | Trung bình | Cờ là dữ liệu trong registry có `helpChecked`; kiểm `--help` đúng phiên bản; test với CLI giả và một lời gọi thật; có thể tắt từng cờ |
| Bỏ qua nghiệm thu/helper làm giảm chất lượng | Trung bình | `acceptance: auto` có điều kiện rõ, đặt lại `always` bằng một dòng; chờ người dùng quyết (mục 5, Phase 5) |
| Số đo sai (định dạng transcript đổi, thiếu `usage`) | Trung bình | Đọc định dạng từ file thật; báo `null` thay vì đoán; test fixture; so tổng với thanh dùng của Claude khi có |
| Script `Publish-RootRepo.ps1` push nhầm | Trung bình | Chỉ `main`, chặn file bí mật, không `--force`/`--no-verify`, chỉ qua `Invoke-Git.ps1`; test với remote tạm |
| Tiết kiệm thật nhỏ hơn ước tính (lịch sử chiếm phần lớn) | Trung bình | Phase 7 và thói quen phiên (chia phase vào phiên mới, không dán log) được ưu tiên; Phase 9 báo thẳng số thật |
| Giữ `Get-DotnetSummary` ở hai nơi sau khi chuyển | Thấp | Chuyển hẳn sang `lib/QuietOutput.ps1`; test `Deliver-JiraTask.ps1 -DryRun` |

## 8. Quyết định (chốt 2026-12-06)

Người dùng giao "làm cho xong, có vấn đề gì thì tự sửa", nên AI điều phối chốt các câu hỏi mở như sau:

> [!important] Quyết định
> 1. Quyền thường trực của `root-git-pusher` áp dụng cho `Publish-RootRepo.ps1` (cùng hành vi, cùng giới hạn `main`). Agent cũ bị xóa.
> 2. Cấp workspace tắt plugin `neon` và `engineering`; giữ Atlassian (Jira). Connector cấp tài khoản chỉ hướng dẫn trong `ai-project/token-diet.md`.
> 3. `acceptance: auto` là mặc định với ngưỡng chặt (verify đạt, tối đa 3 file và 60 dòng); đặt `always` bằng một dòng.
> 4. Mục tiêu: giảm ít nhất 30% cache-read cho một lượt tương đương; Phase 9 báo số thật.
> 5. Quy tắc: plan dài chạy mỗi phase (hoặc nhóm phase) trong một phiên mới, phiên điều phối chỉ giữ plan và một file tiến độ ngắn (ghi vào `agent-usage.md` ở Phase 8).

Bổ sung khi khảo sát gateway (2026-12-06): `agent-gateway.ps1 run` với combo `codex-pool` lỗi "Failed to start AI CLI 'codex'" vì npm cài `codex.cmd`, không có `codex.exe`; sửa `gateway.json` sang `codex.cmd` thì chạy được. Output `run` trả `usage: null` cho kết nối CLI. Phase 4 thêm: `gateway.example.json` dùng `codex.cmd` trên Windows (hoặc ConnectAI tự tìm theo `PATHEXT`), và ghi usage của codex vào usage log nếu đọc được.

## 9. Nhật ký thay đổi

- 2026-12-06: tạo plan (draft) từ số đo của lượt plan 081 và khảo sát code; chưa triển khai. Baseline Phase 0 sẽ ghi vào mục này.
- 2026-12-06: chốt câu hỏi mở (mục 8); thêm Phase 10 (vibe làm worker) và Phase 11 (AI chỉ-chữ sửa code bằng script vá) theo yêu cầu người dùng.
- 2026-12-06: triển khai Phase 0 đến 8, 10, 11. Người làm: Sonnet medium (0, 4, 10; 1, 2, 3, 8; 7, 5; 11), Codex qua `Invoke-AiWorker.ps1` (6). Review chéo qua gateway: Codex (`codex-pool`) xem `Publish-RootRepo`, `Invoke-ScriptPatch`, `lib/ScriptPatch`, orchestrator, `ask-ai`; vibe qua gateway bị timeout 125 giây nên phần `lib/ScriptPatch` chuyển sang Codex. Các lỗi review đã sửa: kiểm nhánh trước khi báo "nothing", chỉ `rebase --abort` khi có rebase, đường dẫn untracked bị git quote tính là thay đổi lớn, kiểm lại link ngay trước khi ghi file vá. 16 bộ test đạt; `Test-GitGuard` còn 1 lỗi có từ trước (`Get-ConnectAI.ps1` gọi git trực tiếp).
- 2026-12-06: lỗi gặp khi chạy thật và đã sửa: gateway không khởi động được `codex` (npm chỉ có `codex.cmd`); vibe không thấy `MISTRAL_API_KEY` và `vibe.exe` vì tiến trình Claude desktop có môi trường cũ (worker đọc lại từ biến User); trần token T1 40k làm vibe dừng `token_limit` (nâng lên 150k/300k/500k/800k, vẫn `--max-price 0`).

> [!warning] Chưa kiểm chứng
> - Baseline Phase 0 (phiên plan 081, còn đang chạy khi đo): phiên chính 255 lượt, output 210.752, cache-read 73.488.689, cache-write 999.003; 17 subagent cache-read 25.096.703 (root-git-pusher 8 lượt 595.554). Kết quả lớn nhất trong lịch sử là `browser_batch` (ảnh chụp).
> - Chưa đo được mức giảm của cờ gọn `claude -p`: CLI `claude` trên máy hết phiên đăng nhập (`claude auth status`: `loggedIn: false`; cần `claude auth login`). Phase 9 cần một lượt tương đương sau khi đăng nhập lại.
> - Đã đo Codex (2026-12-06, `codex exec --json -m gpt-6-luna`, prompt "Reply with exactly: OK"): không cờ 19.900 input (8.064 cached); với `--ephemeral -c project_doc_max_bytes=0` 18.264 input (7.168 cached), tức giảm ~8%. Phần còn lại là system prompt và định nghĩa tool của chính Codex, không cắt được bằng cờ đã xác nhận.

Bổ sung cho orchestrator và script Jira (2026-12-06): executor có `mode: script-patch` (gọi `Invoke-ScriptPatch.ps1` qua combo gateway); profile mới `codex-vibe`, `codex-patch`, `claude-vibe` (không hoặc ít token Claude); `Invoke-JiraOrchestrator.ps1` chuyển tiếp `-Acceptance`/`-Helpers`. Lượt thật `codex-patch` trên worktree thử: plan 51 s, executor script vá 11 s, nghiệm thu 15 s, `accepted`, 0 token Claude. Lỗi tìm ra khi chạy thật và đã sửa trong `ask-ai.ps1`: `-LiveLog` đọc pipe bằng scriptblock trên luồng không có runspace nên task lỗi ngay, stdout không ai đọc và codex `--json` treo đến hết 600 s (planner của mọi lượt orchestrator dùng `-LiveLog`); codex trong `ask-ai` chưa có bộ lọc PATH `pwsh` nên báo "access denied" khi đọc file.

Việc dọn sau khi đóng (2026-12-06): `Get-ConnectAI.ps1` chuyển sang `Invoke-GatedGit`, `Test-GitGuard.ps1` đạt 374/374; worktree thử `082-p6-jira` đã gỡ, nhánh local `082-p6-jira` giữ lại (gateway chỉ cho `-D` nhánh local-only).
> - Tên plugin `engineering@knowledge-work-plugins` chưa xác minh; `neon-postgres@neon` đã đối chiếu với `installed_plugins.json`.
