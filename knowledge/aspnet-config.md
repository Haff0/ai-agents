# ASP.NET Core cấu hình

## K-aspnet-config-001 · User secrets chỉ nạp khi project có UserSecretsId
- Điều cần biết: Ghi chú hay tài liệu nói khóa cấu hình lấy từ user secrets khi chạy local là chưa đủ: project phải có `<UserSecretsId>` trong csproj (hoặc gọi `AddUserSecrets`) thì builder ở môi trường Development mới nạp user secrets. Thiếu thì khóa đọc ra null, và nếu startup kiểm tra bắt buộc thì app dừng ngay.
- Khi nào dùng: Thêm cấu hình bí mật như API key cho ASP.NET Core; app local không khởi động vì thiếu key dù đã `dotnet user-secrets set`; code ghi chú nguồn cấu hình nhưng chưa nối nguồn đó.
- Bằng chứng: https://learn.microsoft.com/en-us/aspnet/core/security/app-secrets
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-17
