# Quy tắc: định dạng C# bằng CSharpier

- Chỉ format phần code đã thay đổi, không format cả file có sẵn (diff bị phình to). Sau khi sửa hoặc tạo file `.cs`, chạy `ai/tools/Format-ChangedCSharp.ps1 <file hoặc thư mục đã sửa>` trước khi báo hoàn thành, cả khi thay đổi được làm bằng shell hoặc script. Không chạy trực tiếp `dotnet csharpier format`.
- Script so với `HEAD`: file mới được format cả file; file có sẵn chỉ nhận những khối format chạm vào dòng đã sửa (khối dính sang dòng kề được giữ nguyên khối). Vì vậy phải chạy trước khi commit.
- Tool được ghim trong `.config/dotnet-tools.json`; nếu thiếu lệnh, chạy `dotnet tool restore`.
- Cấu hình ở `.csharpierrc.yaml`, loại trừ ở `.csharpierignore` (`libs/` là mã vendor, `Migrations/` là mã sinh).
- Không format lại cả repo trong cùng commit với thay đổi logic.
- Claude có hook tự chạy script này sau mỗi Edit/Write `.cs` (`ai/hooks/csharpier-hook.ps1`, đăng ký trong `.claude/settings.json`). Các AI khác không có hook, phải tự chạy script.
