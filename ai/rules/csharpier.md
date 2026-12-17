# Quy tắc: định dạng C# bằng CSharpier

- Chỉ format phần code đã thay đổi, không format cả file có sẵn (diff bị phình to). Sau khi sửa hoặc tạo file `.cs`, chạy `ai/tools/Format-ChangedCSharp.ps1 <file hoặc thư mục đã sửa>` trước khi báo hoàn thành, cả khi thay đổi được làm bằng shell hoặc script. Không chạy trực tiếp `dotnet csharpier format`: hook `ai/hooks/format-guard-hook.ps1` chặn lệnh này của Claude (test: `ai/tools/tests/Test-FormatGuard.ps1`).
- Script so với `HEAD`: file mới được format cả file; file có sẵn chỉ nhận những khối format chạm vào dòng đã sửa (khối dính sang dòng kề được giữ nguyên khối). Khối chỉ được nhận khi mã không đổi (chỉ khác khoảng trắng và dấu phẩy cuối); chỗ formatter di chuyển mã (ví dụ sắp xếp `using`) giữ nguyên bản gốc. Vì vậy phải chạy trước khi commit.
- File `.cs` có sẵn mà bản ở `HEAD` trộn CRLF và LF: sau khi format, script trả lại line ending cũ cho các dòng không đổi; dòng sửa hoặc thêm mới dùng loại chiếm đa số ở `HEAD`; nội dung code không bị đụng. Cần thiết vì công cụ sửa file có thể đổi ending của cả file. File thuần CRLF hoặc thuần LF giữ nguyên. Hệ quả: muốn cố ý chuẩn hóa line ending của file trộn thì commit riêng và không chạy script lên nó trước khi commit.
- Tool được ghim trong `.config/dotnet-tools.json`; nếu thiếu lệnh, chạy `dotnet tool restore`.
- Cấu hình ở `.csharpierrc.yaml`, loại trừ ở `.csharpierignore` (`libs/` là mã vendor, `Migrations/` là mã sinh).
- Repo trong `src/` hoặc `worktree/` không có `.csharpierrc*`/`.editorconfig` riêng: script không để CSharpier lấy `.csharpierrc.yaml` của workspace (space) mà dùng kiểu thụt lề tab hay space chiếm đa số trong các file `.cs` đã commit của repo đó (COR-20261217-002).
- Không format lại cả repo trong cùng commit với thay đổi logic.
- Claude có hook tự chạy script này sau mỗi Edit/Write `.cs` (`ai/hooks/csharpier-hook.ps1`, đăng ký trong `.claude/settings.json`). Các AI khác không có hook, phải tự chạy script.
