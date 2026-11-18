# Thiết lập AI cho repo

> Paths in angle brackets such as `<plans-dir>`, `<project>` and `<repo>` are project settings; resolve them from [ai/project.json](project.json).

Thư mục này là nơi duy nhất chứa quy tắc, hook và skill dùng chung cho mọi AI agent. Các file ở gốc repo (mỗi công cụ buộc phải đặt ở đúng chỗ của nó) chỉ là điểm vào và trỏ về đây.

## Nguồn gốc: kit `ai-kit`

Thư mục `ai/` được cài từ repo `ai-kit` bằng `Install-AiKit.ps1`. Trạng thái cài (phiên bản, các gói đã chọn, hash từng file) nằm ở `ai/.kit-install.json`. `ai-kit` là nguồn chính của quy tắc, hook, skill, agent và công cụ dùng chung:

1. Muốn đổi thứ gì trong `ai/` (trừ `project.json` và `portability-baseline.txt`), sửa trong `ai-kit`, nâng `VERSION`, ghi `CHANGELOG.md`, chạy `tests/Test-Install.ps1`.
2. Cập nhật project: từ checkout `ai-kit` chạy `pwsh Install-AiKit.ps1 -Target <thư mục gốc project>`. File đã sửa cục bộ được giữ và báo.
3. Xem chênh lệch mà không ghi gì: thêm `-Check` (liệt kê `kit newer`, `local edit`, `both changed`, `missing`). Sửa nhanh trong project lúc đang làm việc thì được, nhưng phải chuyển sửa đổi đó sang `ai-kit` rồi cập nhật lại; nếu không `-Check` còn báo `local edit`.
4. File project cố ý khác kit sẽ luôn hiện `local edit`. Ghi lý do trong `ai-project/` của project đó.

## Cấu trúc

- `rules/`: quy tắc bắt buộc, mỗi file một chủ đề. Mọi AI phải đọc hết thư mục này: `plan-groups.md` (sau khi làm plan phải chạy `plan-groups.py --check` và `--apply` nếu sai nhóm), `agent-usage.md` (khi nào và thế nào giao việc cho AI khác; chưa có script gọi chéo, plan 067), `build-test.md` (chỉ build/test khi người dùng yêu cầu rõ), `clean-code-solid.md` (code SOLID, ngắn gọn, dễ đọc; giới hạn cứng và checklist tự kiểm), `plan-customer-overview.md`, `voice.md` (chỉ đọc thành tiếng khi được yêu cầu), `worktree.md` (chọn checkout và quyền Git), `shell-policy.json` (mẫu cảnh báo cho hook).
- `hooks/`: script chạy tự động (hiện chỉ Claude hỗ trợ hook), đăng ký trong `.claude/settings.json`.
  - Gói `dotnet` (xem `packs` trong `kit.json`): rule và hook format file `.cs` sau mỗi Edit/Write. Chỉ mang sang project dùng .NET; hook đăng ký trong `.claude/settings.json`.
  - `sync-agents-hook.ps1`: sau mỗi Edit/Write file `ai/agents/*.md` tự chạy `tools/Sync-ClaudeAgents.ps1` để chép sang `.claude/agents/`.
  - `shell-audit-hook.ps1`: (PreToolUse, `PowerShell|Bash`) ghi nhật ký mọi lệnh shell vào `%LOCALAPPDATA%\AiKit\audit\YYYY-MM-DD.jsonl` (ngoài repo, đã che bí mật, giữ vô thời hạn) và cảnh báo — không chặn — khi lệnh khớp mẫu trong `rules/shell-policy.json`. Plan 047.
  - `audit-daemon/`: tăng tốc `shell-audit-hook.ps1` (đo: khoảng 350-470 ms còn khoảng 75 ms ở lệnh thứ hai trở đi, khoảng 134 ms tính cả lớp `bash` bao ngoài). `AuditClient.cs` là chương trình client nhỏ được `.claude/settings.json` gọi; nó chuyển payload qua named pipe `AiKit-audit-<user>` (chỉ người dùng hiện tại) cho `audit-daemon.ps1` đang chạy nền, daemon chạy đúng `Invoke-ShellAudit` của hook gốc. Daemon tự bật ở lệnh đầu tiên (mất khoảng 1 giây một lần), tự nạp lại khi `shell-audit-hook.ps1` đổi, tự thoát sau 30 phút nhàn rỗi. Cài một lần: `pwsh ai/hooks/audit-daemon/Install-AuditDaemon.ps1` (biên dịch bằng `csc.exe` có sẵn trong Windows, ra `%LOCALAPPDATA%\AiKit\bin\audit-client.exe`, không commit file exe). Chưa cài thì hook chạy như cũ (chậm hơn). Không tới được daemon, hoặc `AI_SHELL_ROUTE=1`, thì client chạy thẳng `shell-audit-hook.ps1`. Dừng daemon: `Install-AuditDaemon.ps1 -Stop`; gỡ: `-Uninstall`. Nhật ký lỗi: `%LOCALAPPDATA%\AiKit\audit-daemon.log`.
  - Hook là cảnh báo/ghi nhật ký, không phải rào chắn: lỗi nội bộ của `shell-audit-hook.ps1` thoát `exit 1` (không chặn) nên lệnh vẫn chạy và có thể không có bản ghi (fail-open). Chỉ khi bật `AI_SHELL_ROUTE=1` mà pane `AI-SHELL` mất thì hook chặn (`exit 2`). Mẫu che bí mật là bản port của `SecretTextRules.cs`; giá trị bắt đầu bằng `$` (biến) cố ý không bị che.
- `project.json`: file duy nhất chứa tên và đường dẫn riêng của project (`project`, `repos`, `paths`, `docsLayout`, `worktreePolicy`, `projectSkillsDir`). Skill và rule dùng token như `<plans-dir>`, `<project>`, `<repo>` và tra giá trị ở đây. Chép `ai/` sang project khác thì chỉ sửa file này.
- `kit.json`: tư cách "kit" dùng lại được của thư mục này. `kitName` (`AiKit`) là tên thư mục trạng thái theo người dùng trên máy (`%LOCALAPPDATA%\AiKit`: nhật ký audit, pipe/mutex, exe đã biên dịch), dùng chung cho mọi project nên không đặt trong `project.json`. `packs.personal` liệt kê phần cá nhân (tutor, read-aloud, speak.ps1, WezTerm cá nhân) nằm trong `ai/` nhưng không thuộc lõi mang sang project khác. `forbidden` là chuỗi lõi không được chứa. `claudeHooks` là các hook mà `Install-AiKit.ps1` ghi vào `.claude/settings.json` của project đích (mục có `pack` chỉ cài kèm gói đó). `docsExamples` là thư mục ví dụ tài liệu chung được miễn quy tắc `docsDir` của script kiểm tra. Kit đã tách thành repo riêng `ai-kit` (cài bằng `Install-AiKit.ps1`); `ai-project/tools/Export-AiKit.ps1` xuất `ai/` sang repo đó và chỉ dùng trong giai đoạn chuyển tiếp.
- `../ai-project/` (ngoài `ai/`, tên theo `projectSkillsDir`): skill và tài liệu chỉ dành cho project này (thư mục `skills/` của nó, `docs-layout.md`, `worktree-policy.md`). Không mang sang project khác.
- `skills/`: nơi duy nhất chứa nội dung skill dùng chung (`<tên>/SKILL.md`, tiếng Anh, không nêu tên repo hay đường dẫn máy). Chọn skill: [`skills/README.md`](skills/README.md). `.claude/skills/`, `.agents/skills/`, `.github/skills/`, `.opencode/skills/` chỉ chứa file redirect cùng frontmatter với bản gốc; sinh lại (cả skill dùng chung lẫn `ai-project/skills`) bằng `tools/Sync-SkillRedirects.ps1` mỗi khi thêm, di chuyển skill hoặc đổi description.
- `agents/`: nơi duy nhất chứa định nghĩa subagent dùng chung (`repo-explorer`: tìm kiếm rẻ bằng haiku; `change-reviewer`: review diff; `codex-reviewer` và `gemini-reader`: bọc `ask-ai.ps1` để gọi Codex/Gemini chỉ-đọc, plan 067, chưa gọi thật). `registry.json` (+ `registry.schema.json`) ghi cách gọi không tương tác/chỉ đọc từng AI CLI cho việc gọi chéo (plan 067, mọi mục còn `verified: false`); không phải subagent nên không được chép sang `.claude/agents/`. Claude chỉ đọc `.claude/agents/`, nên sau khi thêm hoặc sửa chạy `pwsh ai/tools/Sync-ClaudeAgents.ps1` để chép sang đó. `.claude/settings.json` vẫn phải nằm ở `.claude/` (Claude buộc), chỉ trỏ tới hook trong `ai/hooks/`.
- `notes/`: tài liệu tham khảo, không phải quy tắc và không bắt buộc đọc (ví dụ căn cứ của `build-test.md`).
- `tools/`: script tiện ích gọi theo yêu cầu, không tự chạy.
  - `Sync-SkillRedirects.ps1`: sinh lại các redirect skill từ `skills/`.
  - `Test-KitPortability.ps1`: kiểm tra chỉ đọc, báo lỗi (exit 1) nếu lõi của `ai/` còn chứa tên project/repo, đường dẫn máy, tên thư mục trạng thái cũ hoặc đường dẫn `docsDir` viết cứng. Bỏ qua gói `personal` trong `kit.json`. `portability-baseline.txt` liệt kê các file còn nợ đã biết; chỉ được bớt dòng, không thêm.
  - `Migrate-AiKitState.ps1`: chạy một lần mỗi máy sau khi nhận việc đổi tên thư mục trạng thái sang `AiKit`: dừng daemon audit, chuyển thư mục trạng thái cũ sang `%LOCALAPPDATA%\AiKit`, xoá exe cũ. Sau đó chạy lại `Install-AuditDaemon.ps1` (và `Install-WezTermSetup.ps1` nếu dùng WezTerm cá nhân; biến môi trường đổi từ `AI_TOOL_REPO` sang `AI_KIT_REPO`, bản cũ vẫn được đọc làm dự phòng).
  - `ask-ai.ps1`: gọi chéo một AI CLI khác ở chế độ chỉ đọc (plan 067): đọc `agents/registry.json`, chặn lồng nhau qua `AI_CALL_DEPTH` và, trên Windows, qua duyệt cây tiến trình cha, che bí mật, timeout, cắt đầu ra, ghi một dòng `cross-ai-call` vào nhật ký audit; quy tắc ở `rules/agent-usage.md`. Test: `tools/tests/Test-AskAi.ps1` (dùng CLI giả, chạy khi được yêu cầu; 32/32 đạt ngày 2026-11-11). Chưa chạy với CLI thật.
  - `plan-groups.py`: chuyển thư mục plan (`--check` để kiểm tra, `--apply` để chuyển) vào nhóm `done-verified` / `done-unverified` / `not-done` theo dòng Trạng thái và sửa liên kết (`--apply` để thực hiện).
  - `speak.ps1`: đọc văn bản thành tiếng bằng edge-tts (cần `pip install edge-tts`), tự động fallback sang `System.Speech` offline nếu thiếu edge-tts.
  - `wezterm/`: pane PowerShell cố định `AI-SHELL` (`session.ps1`), snippet Lua cho `~/.wezterm.lua` (`wezterm-snippet.lua`; đặt biến `AI_KIT_REPO` hoặc sửa đường dẫn dự phòng), xem nhật ký (`Show-AiShellLog.ps1`), test (`tests/`). Plan 047.
  - `wezterm/personal/`: bản sao cấu hình WezTerm cá nhân đầy đủ (workspace, pane, tab, phím tắt) và `Install-WezTermSetup.ps1` để cài y chang trên máy khác. Xem `wezterm/personal/README.md`.
  - `wezterm/spike/`: thử nghiệm Phase 0 của plan 047, **không dùng thật**; `spike-hook.ps1` ghi payload thô không che bí mật, đừng đăng ký vào `.claude/settings.json`.

### Phạm vi kiểm soát lệnh shell của AI (plan 047)

Xem nhật ký: `ai/tools/wezterm/Show-AiShellLog.ps1 [-Date yyyy-MM-dd|all] [-Decision warned]`. Mở/tìm lại pane cố định: `ai/tools/wezterm/session.ps1`. Định tuyến lệnh `PowerShell` của Claude qua pane `AI-SHELL` mặc định **tắt**; bật bằng cách chạy Claude với `AI_SHELL_ROUTE=1` (khi bật, luật quyền áp lên lệnh forwarder, không phải lệnh gốc — xem plan 047 mục 6).

Chỉ **Claude** được ghi nhật ký và cảnh báo. **Codex, Gemini, Copilot, Cursor, Cline, Windsurf chưa được kiểm soát**: không có hook nên lệnh của chúng không vào nhật ký.

## Kiểm tra và xác nhận công cụ (Verification Runbook)

Khi nâng cấp các hook, rule hoặc danh mục skills, chạy các lệnh sau để kiểm tra:

1. **Kiểm tra đồng bộ Skill Redirects:**
   ```powershell
   pwsh ai/tools/Sync-SkillRedirects.ps1 -Check
   ```
   Nếu báo `stale`, chạy `pwsh ai/tools/Sync-SkillRedirects.ps1` để sinh lại.

2. **Kiểm tra lõi `ai/` còn mang được sang project khác:**
   ```powershell
   pwsh ai/tools/Test-KitPortability.ps1
   ```
   Lỗi mới thì sửa file theo `project.json`/token `<docs-dir>`, đừng thêm vào baseline. Riêng `.claude/settings.json` (deny list đường dẫn docs) phải nằm ở `.claude/` nên vẫn viết cứng; script cài kit sau này sẽ sinh file này từ `docsDir`.

3. **Kiểm tra bộ lọc che bí mật và chính sách Shell Audit:**
   ```powershell
   pwsh -NoProfile -File ai/tools/wezterm/tests/Test-ShellAuditHook.ps1
   ```

4. **Kiểm tra định tuyến lệnh WezTerm (khi dùng WezTerm):**
   ```powershell
   pwsh -NoProfile -File ai/tools/wezterm/tests/Test-AiShellRouting.ps1
   pwsh -NoProfile -File ai/tools/wezterm/tests/Test-ClaudeSessionAudit.ps1
   ```

## Điểm vào theo từng AI (chỉ trỏ về đây, không chứa quy tắc riêng)

| AI | File |
|---|---|
| Codex và agent đọc chuẩn AGENTS | `AGENTS.md` (có hướng dẫn gọi Claude qua `ask-ai.ps1`) |
| Claude | `CLAUDE.md`, `.claude/settings.json` |
| Gemini CLI | `GEMINI.md` |
| Google Antigravity | `AGENTS.md`, `GEMINI.md`, `.agents/skills/` |
| OpenCode | `AGENTS.md`, `.opencode/skills/` |
| GitHub Copilot | `.github/copilot-instructions.md` |
| Cursor | `.cursor/rules/repo-rules.mdc` |
| Windsurf | `.windsurfrules` |
| Cline | `.clinerules` |

## Khi thêm hoặc đổi quy tắc

Thêm hoặc sửa file trong `rules/`; không chép nội dung quy tắc vào các file điểm vào. Thêm AI mới thì tạo file điểm vào theo mẫu trên và ghi vào bảng. Bài học từ lỗi nằm ở `<lessons-dir>/LESSONS.md`.
