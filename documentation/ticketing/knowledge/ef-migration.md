# Ef migration

## K-ef-migration-001 · Thứ tự Database.Migrate() và SqlException bị nuốt
- Điều cần biết: Ngoài Development, Program.cs chạy Database.Migrate() theo thứ tự ApiDbContext, TransactionDbContext, TicketingDbContext, TicketingTransactionDbContext, TicketingCustomerDbContext, MainDbContext (cuối cùng); SqlException bị bắt rỗng (comment retry nhưng không retry) nên app vẫn khởi chạy; dễ gãy nếu migration DB nguồn drop bảng mà migration MainDb cần đọc trước.
- Khi nào dùng: Viết migration chéo giữa Stock/Ticketing và Main DB, app chạy nhưng migration không áp dụng.
- Bằng chứng: `src/Ticketing/BoApi/BoApi/Program.cs:206` (agy đã mở); nguồn jira yt-2558
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15

## K-ef-migration-002 · MigrationsModelDiffer tùy biến của hai Transaction DbContext
- Điều cần biết: TransactionDbContext và TicketingTransactionDbContext dùng MigrationsModelDiffer tùy biến bỏ FK/Index chạm bảng Main (bản Stock bỏ mọi AddForeignKey/DropForeignKey/CreateIndex), để DB sync xóa-nạp bảng Main không vướng FK. Chạy dotnet ef migrations add qua project design-time không đăng ký các differ này sẽ sinh operation khác runtime.
- Khi nào dùng: Tạo migration cho hai Transaction DbContext, PendingModelChangesWarning, migration tự sinh DropForeignKey/CreateIndex.
- Bằng chứng: `src/Ticketing/BoApi/BoApi/Extensions/ServiceCollectionExtensions.cs:71`, `src/Ticketing/BoApi/Entities/Infrastructure/TicketingTransactionDbMigrationsModelDiffer.cs:15` (agy đã mở); nguồn jira yt-2558
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
