# Logging

## K-logging-001 · Serilog đẩy toàn bộ HTTP session lên CloudWatch, chỉ che password
- Điều cần biết: Ticketing bật cả UseSerilogHttpSessionsLogging(HttpSessionInfoToLog.All) lẫn SetupCustomMiddleware, đẩy query string, header, request và response body lên CloudWatch. MaskPasswords chỉ thay giá trị field JSON có tên chứa password cho đúng các route trong PasswordMaskedPaths, không che header Authorization/Cookie hay JWT trong response body.
- Khi nào dùng: Thêm endpoint auth cần che mật khẩu trong log, rà rò dữ liệu auth trong log.
- Bằng chứng: `src/Ticketing/BoApi/BoApi/Program.cs:26`, `src/Ticketing/BoApi/BoApi/Middlewares/ResetTheBodyStreamMiddleware.cs:70`, `src/Ticketing/BoApi/BoApi/Extensions/ApplicationBuilderExtensions.cs:58` (agy đã mở); nguồn jira rail-1615
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
