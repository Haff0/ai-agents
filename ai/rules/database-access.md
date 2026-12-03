# Quy tắc: truy cập database (mọi AI, chỉ đọc)

> Đọc rule này trước khi làm bất cứ việc gì cần dữ liệu từ database. Nếu mâu thuẫn với `AGENTS.md` hoặc `CLAUDE.md` thì hai file đó thắng và phải báo người dùng. `<sql-scripts-dir>`, `<db-connect-dir>` là `paths.sqlScriptsDir`, `paths.dbConnectDir` trong `ai/project.json`.

## Nguyên tắc

- AI **chỉ được SELECT**. Không bao giờ ghi, sửa, xóa dữ liệu hay schema, kể cả trên DB test, kể cả khi được "dọn dẹp". Ngoại lệ duy nhất: dữ liệu do app ghi khi AI chạy app và gọi request test đã được người dùng đồng ý theo `ai/rules/build-test.md`, mục "Chạy app nối UAT"; AI vẫn không tự chạy câu lệnh ghi vào database.
- **Chỉ một cửa**: `ai/tools/db/Invoke-DbQuery.ps1`. Không dùng `sqlcmd`, `Invoke-Sqlcmd`, `bcp`, `sqlpackage`, driver (`SqlConnection`, `pyodbc`...), SSMS tự động hay MCP database khác.
- **Mọi script phải đi qua bộ lọc validate; không chạy trực tiếp script đã tạo.** `<sql-scripts-dir>` chỉ chạy được file `.sql`, và chỉ qua runner. Không viết script (`.ps1`, `.py`, `.sh`, `.js`...) tự kết nối database rồi chạy, dù đặt ở đâu. Hook xét câu lệnh **và nội dung script** ngay trước khi chạy.
- Không chạy `dotnet ef database update` / `drop`, `Update-Database`, `Drop-Database`. Khi cần thay đổi DB: viết đề xuất và nhờ người dùng tự chạy.
- **Không được đọc nội dung bất kỳ file nào trong `<db-connect-dir>`** (kể cả file `.sql`): không mở, in, tìm kiếm, chép, sửa. File connect chỉ được runner dùng để kết nối ngay trước khi chạy script; AI chỉ truyền tên môi trường qua `-Env`.
- Muốn biết có những connection nào: đọc file `paths.dbConnectionsDoc` trong `ai/project.json` (sinh từ tên file). Thiếu hoặc cũ thì chạy `pwsh ai/tools/db/Update-DbConnectionList.ps1`, không mở thư mục connect để xem.
- Runner không in và không ghi log server, tài khoản, mật khẩu hay tên database lấy từ file connect (thông báo lỗi được thay bằng `<hidden>`).
- Bị chặn thì **dừng và báo người dùng**. Không đổi cách viết lệnh để lách, không sửa bộ lọc, hook hay policy.

## Quy trình

Dự án có `ai-project/db-access.md` (đường truy vấn riêng) thì đọc file đó trước khi chọn `-Env`.

1. Lưu query vào `<sql-scripts-dir>/<yyyy-MM-dd>/<task-key>-<mo-ta-ngan>.sql`. Dòng đầu là comment ghi mục đích. Không có `:connect`, `:setvar`, `:r`, `!!`; chuyển database bằng `USE [$(DbName)]` với biến có trong file connect.
2. Kiểm tra trước (không kết nối):
   `pwsh ai/tools/db/Invoke-DbQuery.ps1 -Env <env> -File <script.sql> -ValidateOnly`
3. Chạy:
   `pwsh ai/tools/db/Invoke-DbQuery.ps1 -Env <env> -File <script.sql>`
   Tùy chọn: `-Database <tên setvar>`, `-MaxRows` (mặc định 200), `-TimeoutSec` (60), `-Format table|list|json|csv`.
4. Người dùng chưa nói môi trường nào thì hỏi; không tự đoán và không thử lần lượt nhiều môi trường.
5. Chỉ lấy cột và số dòng cần dùng (`TOP`, điều kiện lọc). Không đưa dữ liệu cá nhân vào log, tài liệu, commit hay dịch vụ ngoài.

Mã thoát: `0` thành công, `1` lỗi, `2` bị bộ lọc chặn.

## Bộ lọc chặn đầu và chặn cuối

| Lớp | Khi nào | Làm gì |
|---|---|---|
| Hook `ai/hooks/db-guard-hook.ps1` | trước mỗi lệnh/đọc/sửa file (chỉ Claude) | chặn client/driver DB, EF update/drop, mọi truy cập thư mục connect (kể cả đọc đệ quy hoặc wildcard đi qua nó); hỏi người dùng khi sửa file của bộ lọc |
| Chặn đầu | trước khi kết nối | script phải nằm trong `<sql-scripts-dir>`; biến được thay trước; parser T-SQL chỉ cho `SELECT`, `DECLARE`, `SET` biến, `IF`, `BEGIN...END`, `PRINT`, `USE` và vài `SET` vô hại; lớp thứ hai chặn từ khóa ghi; chặn `SELECT INTO`, `OPENQUERY`/`OPENROWSET`/`OPENDATASOURCE`, `NEXT VALUE FOR`, hint khóa |
| Phiên | khi kết nối | kiểm quyền login (cảnh báo hoặc từ chối nếu ghi được), mở transaction |
| Chặn cuối | sau mỗi batch | transaction còn nguyên và không có log record ghi; vi phạm thì không trả kết quả; **luôn ROLLBACK**, không bao giờ commit |
| Nhật ký | mỗi lần chạy | `%LOCALAPPDATA%\<kitName>\db-audit\yyyy-MM-dd.jsonl`: môi trường, database, file, SHA-256, kết quả |

Không hỗ trợ temp table, table variable, cursor, `WHILE`, `TRY...CATCH`, gọi stored procedure. Cần các thứ đó thì người dùng tự chạy.

## Giới hạn (phải biết)

- Hook so khớp văn bản nên lách được (ghép chuỗi, gọi qua script khác). AI không có hook (Codex, agy, Copilot, Cursor, opencode) chỉ bị ràng buộc bởi rule này.
- `ROLLBACK` không hoàn tác được thứ nằm ngoài transaction.
- **Rào chắn thật duy nhất là login chỉ có quyền đọc.** Người dùng tạo bằng `ai/tools/db/create-readonly-login.sql`, rồi lưu file connect mới tên `<env>.ro` trong `<db-connect-dir>` (runner tự ưu tiên file này). Khi mọi môi trường đã có, đặt `database.requireReadOnlyLogin` = `true` trong `ai/project.json`.

## Bảo trì

Sau khi sửa bộ lọc, hook hoặc `ai/rules/db-guard-policy.json`: `pwsh ai/tools/tests/Test-DbReadOnly.ps1 -LocalDb`.
