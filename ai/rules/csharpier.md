# Quy tắc: định dạng C# bằng CSharpier

- Sau khi sửa hoặc tạo file `.cs`, luôn chạy `dotnet csharpier format <file hoặc thư mục đã sửa>` trước khi báo hoàn thành. Chạy cả khi thay đổi được làm bằng shell hoặc script.
- Tool được ghim trong `.config/dotnet-tools.json`; nếu thiếu lệnh, chạy `dotnet tool restore`.
- Cấu hình ở `.csharpierrc.yaml`, loại trừ ở `.csharpierignore` (`libs/` là mã vendor, `Migrations/` là mã sinh).
- Không format lại cả repo trong cùng commit với thay đổi logic.
- Claude có hook tự chạy sau mỗi Edit/Write `.cs` (`ai/hooks/csharpier-hook.ps1`, đăng ký trong `.claude/settings.json`). Các AI khác không có hook, phải tự chạy lệnh trên.
