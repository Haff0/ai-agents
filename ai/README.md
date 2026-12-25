# Thiết lập AI cho workspace

Thư mục này là nơi duy nhất chứa quy tắc, hook, agent, skill và công cụ dùng chung cho mọi AI agent (Claude, Codex, Antigravity/agy, Copilot, Cursor, opencode). Các file ở gốc repo (mỗi công cụ buộc phải đặt ở đúng chỗ của nó) chỉ là điểm vào và trỏ về đây; thư mục agent/skill của từng công cụ chỉ chứa bản sinh ra hoặc bản chuyển hướng.

Giá trị riêng của workspace (tên dự án, các repo, thư mục tài liệu) nằm ở `project.json`. Phần đi theo dự án (skill riêng, bố cục tài liệu, quy tắc riêng) nằm ở `../ai-project/`, xem `../ai-project/kit-notes.md`. Skill và rule viết `<docs-dir>`, `<plans-dir>`, `<project>`... nghĩa là giá trị tương ứng trong file đó.

## Cấu trúc

- `rules/`: quy tắc dùng chung, mỗi file một chủ đề. Đọc `workspace-conventions.md` (thẻ quy trình) ở đầu mỗi phiên; các file còn lại chỉ đọc khi đúng với việc đang làm. Nếu một rule mâu thuẫn với `AGENTS.md` hoặc `CLAUDE.md` thì hai file này thắng và phải báo người dùng.
  - `workspace-conventions.md`: **luôn đọc** (thẻ quy trình): các quy tắc luôn áp dụng và bảng "khi nào mới đọc thêm".
  - `git-gateway.md`: mọi lệnh git đi qua `tools/git/Invoke-Git.ps1`, không AI nào gọi `git` trực tiếp; đọc trước mọi việc có git. `git-guard-policy.json`: phần chung của policy.
  - `worktree.md`: luôn làm task trong git worktree riêng — vị trí, base branch của từng repo, tạo, kiểm tra, merge, dọn và gỡ mọi worktree sạch (không còn thay đổi chưa commit).
  - `voice.md`: đọc thành tiếng bằng giọng Andrew đa ngôn ngữ, chỉ khi người dùng yêu cầu.
  - `database-access.md`: truy cập database chỉ đọc qua `tools/db/Invoke-DbQuery.ps1`, bộ lọc chặn đầu/chặn cuối; đọc trước mọi việc cần dữ liệu. `db-guard-policy.json`: mẫu lệnh mà `db-guard-hook.ps1` **chặn**.
  - `docs-reading.md`: đọc `<docs-dir>/` có chọn lọc. Được thực thi bằng `permissions.deny` trong `.claude/settings.json`; hook `doc-read-guard.ps1` (chạy qua `pre-tool-hook.ps1`) chặn Grep, Glob và lệnh shell nhắm vào thư mục đã bị deny.
  - `agent-usage.md`: khi nào và cách giao việc cho AI khác qua `tools/ask-ai.ps1`. Chỉ dùng khi người dùng yêu cầu rõ.
  - `plan-groups.md`: xếp plan vào đúng nhóm tiến độ bằng `tools/plan-groups.py` sau khi làm plan.
  - `plan-customer-overview.md`: tạo `overview.md` (bản tổng quan khách hàng) cùng lúc với mỗi plan mới theo skill `plan-customer-overview`.
  - `clean-code-solid.md`: code mới hoặc sửa phải SOLID, ngắn gọn, dễ đọc; chi tiết cú pháp, đặt tên theo skill coding-standards của dự án (trong `projectSkillsDir`).
  - `build-test.md`: nơi duy nhất nêu khi nào được build/test, giới hạn và cách báo cáo; các file khác chỉ trỏ tới đây. Đã hợp nhất với bước Verification của skill `task-workflow` và với `worktree.md` (khi được chạy thì chạy trong worktree).
  - `shell-policy.json`: mẫu lệnh nguy hiểm mà `shell-audit-hook.ps1` chỉ cảnh báo, không chặn.
  - `response-format.md`: phần riêng của workspace về câu trả lời trong chat (ngôn ngữ, kết luận trước, nêu việc chưa kiểm chứng, nội dung cho Jira/plan); phần chung theo hướng dẫn của app.
  - Gói tùy chọn `dotnet` (xem `kit.json`, mục `packs`): thêm rule và hook định dạng C# sau mỗi lần sửa; chỉ dùng khi dự án có C#.
- `hooks/`: script chạy tự động. `pre-tool-hook.ps1`, `sync-agents-hook.ps1` và hook C# chỉ đăng ký cho Claude trong `.claude/settings.json`; `git-guard-hook.ps1` dùng chung cho mọi AI (`rules/git-gateway.md`).
  - `pre-tool-hook.ps1`: hook `PreToolUse` duy nhất đăng ký cho Claude; chạy `db-guard`, `git-guard`, `build-guard`, `search-guard`, `doc-read-guard`, `format-guard` (gói `dotnet`, bỏ qua khi file không có), `budget-guard` và `shell-audit` trong một process PowerShell. Có lệnh chặn thì chặn; guard không nạp được thì chặn (riêng `Edit|Write` vẫn chạy để sửa guard); lỗi ghi nhật ký không chặn. Nếu chính script này hỏng thì mọi tool bị chặn, người dùng phải sửa tay. Test ở `tools/tests/Test-PreToolHook.ps1`.
  - `git-guard-hook.ps1`: (trước mỗi lệnh shell) chặn `git` gọi trực tiếp. `git/`: git hook dự phòng bật bằng `core.hooksPath`, từ chối thay đổi ref và push của phiên AI không qua gateway.
  - `build-guard-hook.ps1`: (PreToolUse, dùng chung cho mọi AI) khi dự án có skill `fast-build`, chặn `dotnet build`/`dotnet test`/`msbuild` chạy trực tiếp trong `<repos-dir>/<Repo>` hoặc task worktree ngoài `fast-build*`/`migration-*`. Cài cho CLI khác bằng `tools/Install-BuildGuard.ps1`; test ở `tools/tests/Test-BuildGuard.ps1`.
  - `db-guard-hook.ps1`: (PreToolUse, shell, `Read|Grep|Edit|Write`) chặn client/driver database, EF database update/drop và truy cập file connect; hỏi người dùng khi sửa file của bộ lọc, mọi file trong `hooks/`, gateway git (`tools/git/`) và các file policy (`protectedFiles` trong `db-guard-policy.json`). Rule: `rules/database-access.md`.
  - `search-guard-hook.ps1`: (PreToolUse, `Glob|Grep` và shell, chỉ Claude) chặn search hoặc liệt kê thư mục ngoài workspace; vẫn cho mở đúng một file, và search trong memory, tool-results, scratchpad của phiên hiện tại. Phần shell chỉ nhận các lệnh search thông dụng. Test ở `tools/tests/Test-SearchGuard.ps1`.
  - `budget-guard-hook.ps1`: ngân sách mỗi lượt (từ lúc người dùng gửi tin). `UserPromptSubmit` mở ngân sách theo `budget` trong `project.json` (`minutes`, `tokens`; 0 = không giới hạn) hoặc dòng `budget: 20m 300k` / `budget: off` trong tin nhắn, và báo model; PreToolUse (qua `pre-tool-hook.ps1`) chặn mọi tool khi quá giờ hoặc quá token mới (input + cache write + output, tính cả subagent; không tính cache read). Lỗi của hook không chặn. Trạng thái ở `%LOCALAPPDATA%\AiKit\budget\`. Test ở `tools/tests/Test-BudgetGuard.ps1`.
  - `shell-audit-hook.ps1`: (PreToolUse, `PowerShell|Bash`) ghi nhật ký mọi lệnh shell Claude chạy vào `%LOCALAPPDATA%\AiKit\audit\YYYY-MM-DD.jsonl` (ngoài repo, đã che bí mật, giữ vô thời hạn) và cảnh báo — không chặn — khi lệnh khớp mẫu trong `rules/shell-policy.json`. Plan 047.
  - `tool-activity-hook.ps1`: (PreToolUse qua `pre-tool-hook.ps1`, chỉ ghi nhận không chặn) ghi mọi thao tác `Read`, `Grep`, `Glob`, `Edit`, `Write`, `Agent`, `Bash`/`PowerShell` theo thời gian thực vào `%LOCALAPPDATA%\AiKit\runs\<runId>\activity.jsonl` (đã che bí mật, không lưu nội dung file).
  - `sync-agents-hook.ps1`: (PostToolUse, `Edit|Write`) sau khi sửa `agents/*.md` hoặc `agents/registry.json` thì chạy `tools/Sync-Agents.ps1`.
  - Hook định dạng C# của gói `dotnet`: (PostToolUse, `Edit|Write`) format phần đã thay đổi của file `.cs` sau mỗi lần sửa, bằng `tools/Format-ChangedCSharp.ps1`.
  - `format-guard-hook.ps1`: (PreToolUse, shell, gói `dotnet`) chặn chạy trực tiếp lệnh format của formatter C#, bắt dùng `tools/Format-ChangedCSharp.ps1`. Test ở `tools/tests/Test-FormatGuard.ps1`.
  - `doc-read-guard.ps1`: (PreToolUse qua `pre-tool-hook.ps1`, `Read`, `Grep`, `Glob` và shell) chặn đọc cả file docs lớn, Grep không lọc trên thư mục docs, lệnh `cat` wildcard, và Grep/Glob/lệnh shell nhắm vào thư mục bị deny `Read(./<docs-dir>/...)` trong `.claude/settings.json` (gỡ deny thì hook cũng thôi chặn). Lỗi của chính hook không chặn. Test ở `tools/tests/Test-DocReadGuard.ps1`.
  - `auto-scripts-hook.py`: chưa đăng ký. Tự chạy các script tiết kiệm token (`Get-PlanDigest.py`, `Check-PlanIndex.py`, `Test-LogLinks.ps1`) khi tin nhắn nhắc plan hoặc khi sửa plan/log, rồi đưa kết quả vào ngữ cảnh. Đường dẫn lấy từ `project.json`.
  - `guard-daemon/`: chưa đăng ký. Daemon thường trú giữ sẵn `pre-tool-hook.ps1` và client `guard-client.exe` (build bằng `Install-GuardDaemon.ps1`, đặt ở `%LOCALAPPDATA%\AiKit\bin`): mỗi lần gọi công cụ từ khoảng 1,8 s xuống khoảng 0,25 s. Client không gọi được daemon thì tự chạy script trực tiếp, không chạy được nữa thì chặn lệnh; `AI_GUARD_DAEMON=0` buộc chạy trực tiếp. Test: `tools/tests/Test-GuardDaemon.ps1`.
  - `audit-daemon/`: chưa đăng ký. Bản client/daemon tùy chọn cho việc ghi nhật ký; cài bằng `Install-AuditDaemon.ps1`.
- `agents/`: nguồn duy nhất của subagent (định dạng trung lập: `tier`, `access`, `tools`), `registry.json` mô tả từng AI CLI (cách gọi chéo, ánh xạ tier → model) và `orchestrator-profiles.json` định nghĩa các cặp Planner + Executor có khóa mức effort cho `Invoke-AiOrchestrator.ps1`. `tools/Sync-Agents.ps1` sinh file agent cho cả 6 công cụ. Chi tiết và danh sách thư mục sinh ra: `agents/README.md`. `AGENTS.md` cấm dùng subagent khi người dùng chưa yêu cầu, trừ việc đẩy repo gốc, do script `tools/Publish-RootRepo.ps1` làm (không dùng agent).
- `skills/`: skill tổng quát, dùng được cho dự án khác (đường dẫn viết bằng token như `<plans-dir>`). Skill riêng của workspace này nằm ở `../ai-project/skills/`. `.claude/skills`, `.agents/skills`, `.github/skills`, `.opencode/skills` chỉ chứa bản chuyển hướng về hai nơi đó; tạo lại bằng `tools/Sync-SkillRedirects.ps1` (thêm `-Check` để chỉ kiểm tra).
- `tools/`: script tiện ích gọi theo yêu cầu, không tự chạy.
  - `Test-AiSetup.ps1`: **kiểm tra chung chỉ-đọc** (skill redirect + agent + portability). Chạy sau mọi thay đổi trong `ai/`; exit 1 khi có lỗi. Cảnh báo (không tính là lỗi) khi file được `@` nạp trong `CLAUDE.md` không tồn tại.
  - `Sync-Agents.ps1`: sinh agent cho từng công cụ từ `agents/*.md` (`-Check` chỉ báo lệch). `Sync-SkillRedirects.ps1`: sinh skill redirect.
  - `git/Invoke-Git.ps1`: lối duy nhất để AI chạy git; `git/lib/GitGateway.ps1` là phần kiểm tra dùng chung với script; `git/Install-GitGuard.ps1` cài hook (người dùng chạy); test ở `tools/tests/Test-GitGuard.ps1`.
  - `db/Invoke-DbQuery.ps1`: lối duy nhất để AI truy vấn database (chỉ SELECT, luôn rollback); `db/Update-DbConnectionList.ps1` ghi danh sách môi trường (từ tên file) vào `paths.dbConnectionsDoc`; `db/create-readonly-login.sql` chỉ người dùng chạy; test ở `tools/tests/Test-DbReadOnly.ps1`.
  - `ask-ai.ps1`: lời gọi chéo chỉ-đọc, một câu hỏi, có che bí mật, độ sâu và nhật ký (xem `rules/agent-usage.md`); test ở `tools/tests/Test-AskAi.ps1`. Nhiều việc chữ-vào-chữ-ra cùng lúc: gateway là pack tùy chọn `gateway` của kit (mã .NET, tại `ai/tools/agent-gateway/`) (mục "Gateway" của `rules/agent-cli-details.md`).
  - `plan-groups.py`: kiểm tra/chuyển plan sang đúng nhóm tiến độ (`--check`, `--apply`).
  - Tự động hóa task (đường dẫn lấy từ `project.json`, không ghi cứng): `Start-JiraTask.ps1` (log và worktree một lần), `Finish-Task.ps1` (status, kiểm link, publish), `New-TaskLog.ps1`, `Set-TaskStatus.ps1`, `Test-LogLinks.ps1` (log task); `New-TaskWorktree.ps1`, `Remove-TaskWorktree.ps1` (worktree; repo mặc định là `project`, base lấy từ `devBranch` trong file `reposFile`); `Publish-Docs.ps1` (commit và push tài liệu); `Get-PlanDigest.py`, `Check-PlanIndex.py`, `New-PlanOverview.ps1` (plan); `Add-Correction.ps1`, `Get-LessonCandidates.py` (bài học); `Get-DueCards.py` (ôn tập của skill `tutor`); `Measure-Complexity.py` (bước đầu của skill `complexity-triage`); `Invoke-AiWorker.ps1` (một worker), `Invoke-AiWorkerBatch.ps1` (tối đa 4 worker song song), `Invoke-AiOrchestrator.ps1` (vòng 4 bước Planner chỉ-đọc ↔ Executor nhanh ↔ Re-plan ↔ Nghiệm thu theo profile cố định, hỗ trợ `-StopAfterPlan`/`-PlanFile`, kèm `lib/Orchestrator.ps1` và test `tests/Test-AiOrchestrator.ps1`), `Invoke-JiraOrchestrator.ps1` (wrapper cho Jira task tự tạo brief đủ quy tắc, nối `-UseFastBuild` và sinh sẵn `delegatedLogBlock`, kèm test `tests/Test-JiraOrchestrator.ps1`), `runs-dashboard/` (live runs dashboard: .NET reader plus React web app that reads the run state written by `lib/RunState.ps1`; build with `runs-dashboard/scripts/Build-RunsDashboard.ps1`, start and open with `runs-dashboard/scripts/Start-RunsDashboard.ps1`, stop with `-Stop`; the page gets its token through `#token=...`; read `runs-dashboard/README.md` first because the built-in terminal is a real shell), `Open-RunsDashboard.ps1` (thin wrapper of `Start-RunsDashboard.ps1`; the `agent-gateway` no longer serves a dashboard), `Get-AgentRoute.ps1` (chọn đường theo độ khó và mức dữ liệu, không gọi AI), `Get-AiUsageReport.ps1` (lượt gọi, lỗi và lần thành công cuối theo tài khoản và đường: ask-ai, worker, gateway), `Test-AgentConfigDrift.ps1` (tài khoản codex và model khớp nhau giữa registry, overlay và cấu hình gateway; chạy trong `Test-AiSetup.ps1`) (giao một việc cho AI khác trong worktree; lệnh build/test cho phép lấy từ `workerAllowedTools`), `Get-AiUsageReport.ps1`; `accounts/New-*Account.ps1` (thêm tài khoản phụ cho claude/codex/gemini); `lib/`, `templates/` là phần dùng chung. Danh sách đầy đủ: `tools/`.
  - `speak.ps1`: đọc văn bản thành tiếng bằng edge-tts (cần `pip install edge-tts`).
  - `web-capture/`: Playwright điều khiển Edge đã cài, ghi API trả lỗi (`calls.jsonl`, header bí mật bị che); đăng nhập một lần bằng `--mode login`, AI chạy `--mode steps`. Xem `web-capture/README.md`.
  - `wezterm/`: phiên PowerShell cố định `AI-SHELL` trong WezTerm (`session.ps1`), snippet Lua dán vào `~/.wezterm.lua` (`wezterm-snippet.lua`), test (`tests/`). Plan 047.
  - `Test-KitPortability.ps1`, `portability-baseline.txt`, `Migrate-AiKitState.ps1`: công cụ của quy trình "kit" (kiểm tra `ai/` có mang nội dung riêng của dự án hay không, chuyển thư mục trạng thái tên cũ sang `AiKit` trên mỗi máy). `Test-KitPortability.ps1` do `Test-AiSetup.ps1` gọi.
  - `laya/`: môi trường Python cục bộ (~900 MB, bị `.gitignore` của chính nó bỏ qua), không thuộc thiết lập chung. Đừng để `Test-KitPortability.ps1` quét nó.
- `project.json`: tên dự án, danh sách repo, các thư mục tài liệu, `docsLayout` (`../ai-project/docs-layout.md`), `projectSkillsDir` (`../ai-project/skills`) và `worktreePolicy` (`rules/worktree.md`).
- `kit.json`, `.kit-install.json`: manifest và trạng thái cài của quy trình kit. `.kit-install.json` đã lỗi thời so với các file hiện có và không có script cài trong repo; đừng dựa vào nó.
- `notes/`: ghi chú tham khảo, không bắt buộc đọc.
- `claude-mods/`: mod tùy chọn đổi giao diện app Claude (`navy-theme`, và `navy-theme-still` có hình nền tĩnh). Cài trên từng máy bằng `claude-mods/Install-ClaudeMod.ps1`, xem `claude-mods/README.md`.

### Phạm vi kiểm soát lệnh shell của AI (plan 047)

Xem nhật ký: `ai/tools/wezterm/Show-AiShellLog.ps1 [-Date yyyy-MM-dd|all] [-Decision warned]`. Mở/tìm lại pane cố định: `ai/tools/wezterm/session.ps1`. Định tuyến lệnh `PowerShell` của Claude qua pane `AI-SHELL` mặc định **tắt**; bật bằng cách chạy Claude với `AI_SHELL_ROUTE=1` (khi bật, luật quyền áp lên lệnh forwarder, không phải lệnh gốc — xem plan 047 mục 6).

Chỉ **Claude** được ghi nhật ký và cảnh báo (hook). **Codex, agy, Copilot, Cursor, opencode chưa vào nhật ký này**; chỉ nhìn thấy được lệnh của chúng trong pane WezTerm tương ứng. Riêng lệnh git của mọi AI được chặn và ghi log theo `rules/git-gateway.md`.

**Rovo Dev** không có cấu hình cấp dự án và chưa có tài liệu về hook chặn lệnh, nên trên mỗi máy phải sửa tay `~/.rovodev/config.yml`: mục `toolPermissions.powershell.env` đặt `AI_AGENT: rovodev` để git hook (`hooks/git/ai-session-guard.sh`) nhận ra phiên AI và chặn git gọi thẳng. Để `toolPermissions.powershell.default: ask` và thêm một quy tắc `allow` (regex, có `(?i)^...$`) chỉ khớp lệnh đọc (`Get-ChildItem`, `Get-Content`, `Select-String`...) với đường dẫn tương đối hoặc nằm trong workspace, không có `..`, `~`, `|`, `;`, `&`, `>`, `$`; lệnh khác vẫn hỏi người dùng. Không chạy `--yolo` và không dùng `--worktree` của Rovo Dev (tạo worktree trong `<repo>/.rovodev/worktrees` từ nhánh mặc định, trái `rules/worktree.md`). `build-guard`, `db-guard`, `search-guard` chưa áp được cho Rovo Dev.

Quy tắc làm việc chung nằm ở `AGENTS.md`; quy tắc worktree nằm ở `rules/worktree.md`; bài học rút ra từ lỗi ở `<lessons-dir>/LESSONS.md`.

## Điểm vào theo từng AI (chỉ trỏ về đây, không chứa quy tắc riêng)

Mọi file điểm vào dùng cùng một chỉ dẫn: đọc `rules/workspace-conventions.md`, rồi chỉ đọc file khác khi đúng điều kiện trong đó. Riêng `CLAUDE.md` nạp sẵn file này, `AGENTS.md` và `LESSONS.md` bằng cú pháp `@`.

| AI | File điểm vào | Agent sinh ra từ `agents/` | Skill (chuyển hướng) |
|---|---|---|---|
| Claude | `CLAUDE.md`, `.claude/settings.json` (đăng ký hook và `deny`) | `.claude/agents/` | `.claude/skills/` |
| Codex (và agent đọc chuẩn AGENTS) | `AGENTS.md` | `.codex/agents/*.toml` | `.agents/skills/` |
| Antigravity (`agy`) | `GEMINI.md`, `AGENTS.md` | không có định dạng subagent, không sinh | `.agents/skills/` (dùng chung với Codex) |
| GitHub Copilot | `.github/copilot-instructions.md` | `.github/agents/*.agent.md` | `.github/skills/` |
| Cursor | `.cursor/rules/repo-rules.mdc`, `.cursorrules` (file cũ) | `.cursor/agents/` | chưa có thư mục riêng (chưa cài, chưa kiểm chứng) |
| opencode | `AGENTS.md` | `.opencode/agents/` | `.opencode/skills/` |
| Mistral Vibe | `AGENTS.md` (tự nạp), `.vibe/config.toml` (quyền, deny, skill_paths) | `.vibe/agents/*.toml` | `.agents/skills/` (qua `skill_paths`) |
| Rovo Dev (`acli rovodev`) | `AGENTS.md` (tự nạp ở thư mục đang chạy và thư mục cha); cấu hình chỉ có cấp máy `~/.rovodev/config.yml` | chưa sinh agent | `.agents/skills/` (tự đọc) |
| Cline | `.clinerules` | chưa sinh agent | chưa có thư mục riêng |
| Windsurf | `.windsurfrules` | chưa sinh agent | chưa có thư mục riêng |

Agent sinh ra đã được kiểm với CLI thật cho Claude, Copilot và Cursor (2026-11-25). Codex và opencode: định dạng theo tài liệu của hãng nhưng **chưa kiểm chứng** (xem `agents/README.md`); `ask-ai.ps1` thì đã chạy thật với cả 6 CLI.

## Khi thêm hoặc đổi quy tắc

Thêm file vào `rules/` (hoặc sửa file có sẵn) và thêm một dòng vào danh sách ở trên. Không chép nội dung quy tắc vào các file điểm vào. Thêm AI mới thì làm theo mục "Adding a CLI" trong `agents/README.md` và ghi vào bảng. Sau khi thêm skill hoặc đổi frontmatter, chạy `tools/Sync-SkillRedirects.ps1`; sau khi thêm hoặc đổi agent, chạy `tools/Sync-Agents.ps1`; cuối cùng chạy `tools/Test-AiSetup.ps1`.
