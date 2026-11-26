# Bộ thiết lập WezTerm cá nhân (workspace, pane, tab)

Bản sao toàn bộ cấu hình WezTerm đang dùng, để cài lại y chang trên máy khác. Khác với `../wezterm-snippet.lua` (chỉ là đoạn AI-SHELL của plan 047), thư mục này là cấu hình đầy đủ.

A second, separate setup (startup question, shared look, work workspaces) lives in [`company/`](company/README.md); the steps below do not install it.

## Cài trên máy mới

Yêu cầu: Windows, đã clone repo này. Cần thêm (không tự cài): `git`, `gh` (chạy `gh auth login`), Docker Desktop (cho pane Docker), .NET SDK (để build `agent-state.exe`).

```powershell
pwsh ai/tools/wezterm/personal/Install-WezTermSetup.ps1
```

Script cần PowerShell 7. Máy chưa có: chạy trước `winget install --id Microsoft.PowerShell -e`, mở `pwsh` mới rồi chạy script; script tự cài WezTerm bằng `winget`. Sau đó đóng hẳn WezTerm rồi mở lại (hoặc `Ctrl+Alt+T`).

Script chạy lại an toàn nhiều lần. Tuỳ chọn: `-SkipPrograms`, `-SkipClaudeHooks`, `-SkipShortcut`, `-RepoPath <đường dẫn repo>`.

## Script làm gì

1. Cài PowerShell 7 và WezTerm (winget) nếu thiếu.
2. Chép `wezterm.lua` thành `~\.wezterm.lua` (file cũ được sao lưu `.bak-<giờ>`).
3. Chép `panes\*.ps1` vào `%LOCALAPPDATA%\AiKit\panes` và `open-wezterm.ps1` vào `%LOCALAPPDATA%\AiKit`.
4. Đặt biến môi trường người dùng `AI_KIT_REPO` trỏ tới checkout này (cấu hình đọc repo từ đây).
5. Build `agent-state.exe` vào `%LOCALAPPDATA%\AiKit\bin` và thêm 3 hook (`UserPromptSubmit`, `Notification`, `Stop`) vào `~\.claude\settings.json`, giữ nguyên phần còn lại và sao lưu trước. Chỉ phiên Claude mở sau đó mới dùng hook.
6. Tạo shortcut Start Menu "WezTerm AI" với phím `Ctrl+Alt+T` (đưa WezTerm lên trước hoặc mở nếu chưa chạy).

## Giữ hai bản đồng bộ

Sửa cấu hình sống ở `~\.wezterm.lua` và `%LOCALAPPDATA%\AiKit\panes\`. Khi muốn lưu lên git, chép ngược vào thư mục này rồi commit:

```powershell
Copy-Item $HOME\.wezterm.lua ai/tools/wezterm/personal/wezterm.lua -Force
Copy-Item $env:LOCALAPPDATA\AiKit\panes\*.ps1 ai/tools/wezterm/personal/panes -Force
```

Dòng `local repo = ...` ở đầu `wezterm.lua` trong repo dùng `AI_KIT_REPO` hoặc `~\source\repos\<workspace-folder>` (đặt `AI_KIT_REPO` để khỏi phải sửa); không để đường dẫn máy cụ thể trong bản commit.

## Nội dung

| File | Vai trò |
|---|---|
| `wezterm.lua` | Cấu hình đầy đủ: 5 workspace (Home, Review, Manage, BA, Ops), tab/pane, phím tắt, lazy load, ảnh chụp pane, ngủ tab |
| `panes/*.ps1` | Script cho từng pane tự làm mới (git, CI, PR, plan, Docker, audit, IIS...). `gh-cache.ps1` là đệm `gh` dùng chung. Tab IIS của OPS: `iis.ps1` (dịch vụ, pool, worker; danh sách site cần WezTerm chạy quyền admin), `iis-traffic.ps1` (performance counter), `iis-events.ps1` (Event Log) |
| `open-wezterm.ps1` | Đưa WezTerm lên trước hoặc mở mới (gán `Ctrl+Alt+T`) |
| `agent-state/` | Mã nguồn `agent-state.exe`: hook Claude ghi trạng thái phiên (working/waiting/idle) để hiện dấu `!N` |
| `Install-WezTermSetup.ps1` | Cài đặt mọi thứ ở trên |

## Phím tắt chính

`Alt+1..5` đổi workspace, `Alt+W` danh sách workspace, `Alt+A` AI-SHELL, `Alt+Shift+R` dựng lại workspace, `Alt+T` tab task, `Alt+D` diff nhánh, `Ctrl+1..9` đổi tab, `Ctrl+Alt+Q` thoát (lưu ảnh chụp), `Ctrl+Alt+Shift+K` tắt cưỡng bức. Đầy đủ ở phần Keys trong `wezterm.lua`.

## Giới hạn

- Chỉ Windows. Pane Cost cần `HRM_API_URL`, `HRM_API_KEY`, `HRM_PROJECT_ID` (biến người dùng); thiếu thì tab Cost tự ẩn.
- Cấu hình dùng bản WezTerm 20240203 trở lên. Dữ liệu trạng thái (ảnh chụp, workspace gần nhất) nằm ngoài repo, trong `%LOCALAPPDATA%\AiKit`.
