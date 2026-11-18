# Ghi chú về ai-kit trong project này

Quy trình chung (sửa ở kit, cập nhật bằng `Install-AiKit.ps1`, `-Check`) nằm ở mục "Nguồn gốc: kit `ai-kit`" của [ai/README.md](../ai/README.md). File này chỉ ghi phần riêng của project.

- **Vị trí kit:** `C:\Users\user\source\repos\ai-kit` (git cục bộ, chưa có remote). Chưa đẩy lên đâu; khi có remote, ghi URL vào đây.
- **Gói đã cài:** `dotnet` (project dùng .NET) và `personal` (tutor, read-aloud, `speak.ps1`, WezTerm cá nhân). Trạng thái ở `ai/.kit-install.json`.
- **Khác kit có chủ đích:** `ai/agents/registry.json` mang đường dẫn bằng chứng của plan 067 trong project này, còn bản trong kit đã bỏ đường dẫn, nên `Install-AiKit.ps1 -Check` luôn báo `local edit` cho file này và lệnh cập nhật giữ nguyên bản của project. `ai/tools/portability-baseline.txt` thuộc về project (kit chỉ cấp bản rỗng ban đầu).
- **Mỗi máy cần chạy một lần** sau khi nhận đổi tên `AITool` thành `AiKit`: `pwsh ai/tools/Migrate-AiKitState.ps1` rồi `pwsh ai/hooks/audit-daemon/Install-AuditDaemon.ps1` (và `Install-WezTermSetup.ps1` nếu dùng WezTerm cá nhân).
- **Export một chiều đã khoá:** `ai-project/tools/Export-AiKit.ps1` từ chối chạy vì `ai/.kit-install.json` tồn tại. Chỉ dùng `-AllowOverwrite` để gieo lại kit từ repo này khi có chủ đích.
