# Thiết lập AI cho workspace

Thư mục này là nơi duy nhất chứa quy tắc, hook, skill và công cụ dùng chung cho mọi AI agent. Các file ở gốc repo (mỗi công cụ buộc phải đặt ở đúng chỗ của nó) chỉ là điểm vào và trỏ về đây.

Giá trị riêng của workspace (tên dự án, các repo, thư mục tài liệu) nằm ở `project.json`. Phần đi theo dự án (skill riêng, bố cục tài liệu) nằm ở `../ai-project/`, xem `../ai-project/kit-notes.md`. Skill và rule viết `<docs-dir>`, `<plans-dir>`, `<project>`... nghĩa là giá trị tương ứng trong file đó.

## Cấu trúc

- `rules/`: quy tắc dùng chung, mỗi file một chủ đề. Đọc file đúng với việc đang làm; nếu một rule mâu thuẫn với `AGENTS.md` hoặc `CLAUDE.md` thì hai file này thắng và phải báo người dùng.
  - `worktree.md`: luôn làm task trong git worktree riêng — vị trí, base branch của từng repo, tạo, kiểm tra, merge, dọn và gỡ mọi worktree sạch (không còn thay đổi chưa commit).
  - `csharpier.md`: định dạng C# bằng CSharpier.
  - `voice.md`: đọc thành tiếng bằng giọng Andrew đa ngôn ngữ, chỉ khi người dùng yêu cầu.
  - `docs-reading.md`: đọc `<docs-dir>/` có chọn lọc. Được thực thi bằng `permissions.deny` trong `.claude/settings.json`; hook `doc-read-guard.ps1` là tùy chọn và chưa được đăng ký.
  - `agent-usage.md`: khi nào và cách giao việc cho AI khác qua `tools/ask-ai.ps1`. Chỉ dùng khi người dùng yêu cầu rõ.
  - `plan-groups.md`: xếp plan vào đúng nhóm tiến độ bằng `tools/plan-groups.py` sau khi làm plan.
  - `plan-customer-overview.md`: tạo `overview.md` (bản tổng quan khách hàng) cùng lúc với mỗi plan mới theo skill `plan-customer-overview`.
  - `clean-code-solid.md`: code mới hoặc sửa phải SOLID, ngắn gọn, dễ đọc; chi tiết cú pháp, đặt tên theo skill `csharp-coding-standards`.
  - `build-test.md`: mặc định kiểm bằng đọc mã nguồn; chỉ build/test khi người dùng yêu cầu rõ. Đã hợp nhất với bước Verification của skill `task-workflow` và với `worktree.md` (khi được chạy thì chạy trong worktree).
  - `shell-policy.json`: mẫu lệnh nguy hiểm mà `shell-audit-hook.ps1` chỉ cảnh báo, không chặn.
  - `response-format.md`: định dạng câu trả lời trong chat (kết luận trước, chi tiết theo lớp, khi nào hỏi người dùng, khung ngắn cho việc theo plan/Jira task).
- `hooks/`: script chạy tự động (hiện chỉ Claude hỗ trợ hook). Chỉ hai hook đầu được đăng ký trong `.claude/settings.json`.
  - `shell-audit-hook.ps1`: (PreToolUse, `PowerShell|Bash`) ghi nhật ký mọi lệnh shell Claude chạy vào `%LOCALAPPDATA%\AITool\audit\YYYY-MM-DD.jsonl` (ngoài repo, đã che bí mật, giữ vô thời hạn) và cảnh báo — không chặn — khi lệnh khớp mẫu trong `rules/shell-policy.json`. Plan 047.
  - `csharpier-hook.ps1`: (PostToolUse, `Edit|Write`) format file `.cs` sau mỗi lần sửa.
  - `doc-read-guard.ps1`: chưa đăng ký. Chặn đọc cả file docs lớn, Grep không lọc trên thư mục docs, lệnh `cat` wildcard.
  - `sync-agents-hook.ps1`: chưa đăng ký. Sau khi sửa `agents/*.md` thì chép sang `.claude/agents/`.
  - `auto-scripts-hook.py`: chưa đăng ký. Tự chạy các script tiết kiệm token (`Get-PlanDigest.py`, `Check-PlanIndex.py`, `Test-LogLinks.ps1`) khi tin nhắn nhắc plan hoặc khi sửa plan/log, rồi đưa kết quả vào ngữ cảnh. Đường dẫn lấy từ `project.json`.
  - `audit-daemon/`: chưa đăng ký. Bản client/daemon tùy chọn cho việc ghi nhật ký; cài bằng `Install-AuditDaemon.ps1`.
- `agents/`: định nghĩa subagent (nguồn chính) và `registry.json` mô tả khả năng của từng AI CLI. `tools/Sync-ClaudeAgents.ps1` chép sang `.claude/agents/`. `AGENTS.md` cấm dùng subagent khi người dùng chưa yêu cầu.
- `skills/`: skill tổng quát, dùng được cho dự án khác (đường dẫn viết bằng token như `<plans-dir>`). Skill riêng của workspace này (`git-conventions`, `csharp-coding-standards`, `postman-collection-item-runner`) nằm ở `../ai-project/skills/`. `.claude/skills`, `.agents/skills`, `.github/skills`, `.opencode/skills` chỉ chứa bản chuyển hướng về hai nơi đó; tạo lại bằng `tools/Sync-SkillRedirects.ps1` (thêm `-Check` để chỉ kiểm tra).
- `tools/`: script tiện ích gọi theo yêu cầu, không tự chạy.
  - `ask-ai.ps1`: lối gọi chéo duy nhất sang AI khác (xem `rules/agent-usage.md`); test ở `tools/tests/Test-AskAi.ps1`.
  - `plan-groups.py`: kiểm tra/chuyển plan sang đúng nhóm tiến độ (`--check`, `--apply`).
  - Tự động hóa task (đường dẫn lấy từ `project.json`, không ghi cứng): `New-TaskLog.ps1`, `Set-TaskStatus.ps1`, `Test-LogLinks.ps1` (log task); `New-TaskWorktree.ps1`, `Remove-TaskWorktree.ps1` (worktree; repo mặc định là `project`, base lấy từ `devBranch` trong file `reposFile`); `Publish-Docs.ps1` (commit và push tài liệu); `Get-PlanDigest.py`, `Check-PlanIndex.py`, `New-PlanOverview.ps1` (plan); `Add-Correction.ps1`, `Get-LessonCandidates.py` (bài học); `Get-DueCards.py` (ôn tập của skill `tutor`); `Measure-Complexity.py`, `Test-WorkPackages.py`, `Test-WorkPackageResult.py` (work package); `Invoke-AiWorker.ps1` (giao một việc cho AI khác trong worktree; lệnh build/test cho phép lấy từ `workerAllowedTools`), `Get-AiUsageReport.ps1`; `accounts/New-*Account.ps1` (thêm tài khoản phụ cho claude/codex/gemini); `lib/`, `templates/` là phần dùng chung. Danh sách đầy đủ: `tools/`.
  - `speak.ps1`: đọc văn bản thành tiếng bằng edge-tts (cần `pip install edge-tts`).
  - `wezterm/`: phiên PowerShell cố định `AI-SHELL` trong WezTerm (`session.ps1`), snippet Lua dán vào `~/.wezterm.lua` (`wezterm-snippet.lua`), test (`tests/`). Plan 047.
  - `Sync-ClaudeAgents.ps1`, `Sync-SkillRedirects.ps1`: đồng bộ agent và skill sang thư mục từng công cụ.
  - `Test-KitPortability.ps1`, `portability-baseline.txt`, `Migrate-AiKitState.ps1`: công cụ của quy trình "kit" (kiểm tra `ai/` có mang nội dung riêng của dự án hay không, chuyển thư mục trạng thái). Quy trình này chưa được dùng cho workspace này.
  - `laya/`: môi trường Python cục bộ (~900 MB, bị `.gitignore` của chính nó bỏ qua), không thuộc thiết lập chung. Đừng để `Test-KitPortability.ps1` quét nó.
- `project.json`: tên dự án, danh sách repo, các thư mục tài liệu, `docsLayout` (`../ai-project/docs-layout.md`), `projectSkillsDir` (`../ai-project/skills`) và `worktreePolicy` (`rules/worktree.md`).
- `kit.json`, `.kit-install.json`: manifest và trạng thái cài của quy trình kit. `.kit-install.json` đã lỗi thời so với các file hiện có và không có script cài trong repo; đừng dựa vào nó.
- `notes/`: ghi chú tham khảo, không bắt buộc đọc.

### Phạm vi kiểm soát lệnh shell của AI (plan 047)

Xem nhật ký: `ai/tools/wezterm/Show-AiShellLog.ps1 [-Date yyyy-MM-dd|all] [-Decision warned]`. Mở/tìm lại pane cố định: `ai/tools/wezterm/session.ps1`. Định tuyến lệnh `PowerShell` của Claude qua pane `AI-SHELL` mặc định **tắt**; bật bằng cách chạy Claude với `AI_SHELL_ROUTE=1` (khi bật, luật quyền áp lên lệnh forwarder, không phải lệnh gốc — xem plan 047 mục 6).

Chỉ **Claude** được ghi nhật ký và cảnh báo (hook). **Codex, Gemini, Copilot, Cursor chưa được kiểm soát**: không có hook nên lệnh của chúng không vào nhật ký; chỉ nhìn thấy được trong pane WezTerm tương ứng.

Quy tắc làm việc chung nằm ở `AGENTS.md`; quy tắc worktree nằm ở `rules/worktree.md`; bài học rút ra từ lỗi ở `documentation/lessons/LESSONS.md`.

## Điểm vào theo từng AI (chỉ trỏ về đây, không chứa quy tắc riêng)

| AI | File |
|---|---|
| Codex và agent đọc chuẩn AGENTS | `AGENTS.md` |
| Claude | `CLAUDE.md`, `.claude/settings.json` (đăng ký hook và `deny`) |
| Gemini CLI | `GEMINI.md` |
| GitHub Copilot | `.github/copilot-instructions.md` |
| Cursor | `.cursor/rules/repo-rules.mdc`, `.cursorrules` |
| Cline | `.clinerules` |
| Windsurf | `.windsurfrules` |

## Khi thêm hoặc đổi quy tắc

Thêm file vào `rules/` (hoặc sửa file có sẵn) và thêm một dòng vào danh sách ở trên. Không chép nội dung quy tắc vào các file điểm vào. Thêm AI mới thì tạo file điểm vào theo mẫu ở trên và ghi vào bảng. Sau khi thêm skill hoặc đổi frontmatter, chạy `tools/Sync-SkillRedirects.ps1`.
