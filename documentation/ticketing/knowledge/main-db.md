# Main db

## K-main-db-001 · Số order sinh bằng main.GenOrderNo
- Điều cần biết: Số order sinh bằng procedure main.GenOrderNo trên Main DB (migration MainDb Add_Sp_GenOrderNo, cùng logic tickets.GenOrderNo cũ); TicketingBookingService và TicketingCustomerService gọi OrderNos.FromSqlRaw("main.GenOrderNo"). Log YT-2559 ghi Main thiếu procedure là trạng thái cũ, code hiện tại đã sửa.
- Khi nào dùng: Lỗi sinh OrderNo, GenOrderNo, procedure sau khi tách Main DB.
- Bằng chứng: `src/Ticketing/BoApi/Entities/Migrations/MainDb/20261130100000_Add_Sp_GenOrderNo.cs:19`, `src/Ticketing/BoApi/Services/Implement/TicketingBookingService.cs:4681` (đã mở); nguồn jira yt-2559
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15

## K-main-db-002 · Synonym giữ stored procedure cũ chạy sau khi tách Main DB
- Điều cần biết: Stored procedure cũ vẫn đọc bảng đã chuyển sang Main qua synonym: MainSynonymSql.CreateSynonyms (namespace Entities, internal) tạo hoặc trỏ lại synonym giữ tên cũ trỏ sang bảng Main, bỏ qua tên đang là object khác (bảng cũ chưa drop). Dùng trong migration.
- Khi nào dùng: Report hoặc procedure lỗi invalid object sau khi tách Main DB; thêm synonym cho bảng mới chuyển.
- Bằng chứng: `src/Ticketing/BoApi/Entities/Extensions/MainSynonymSql.cs:18` (đã mở); nguồn jira yt-2559, yt-2616
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15

## K-main-db-003 · Tên DbSet bảng report là số nhiều
- Điều cần biết: Bảng report có DbSet số nhiều (ReportSetups, ReportFilters, ReportFilterMaps) trong ApiDbContext; ticket và QA hay gọi tên số ít; log ghi bên Ticketing bảng có tiền tố Ticketing trong schema tickets.
- Khi nào dùng: QA không tìm thấy bảng report, tìm bảng report sau khi tách Main DB.
- Bằng chứng: `src/Ticketing/BoApi/Entities/ApiDbContext.cs:234` (đã mở DbSet; tên bảng thật theo log, unverified); nguồn jira yt-2610
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15

## K-main-db-004 · Đọc Main qua IMainReferenceService; UnitOfWork lưu hai transaction
- Điều cần biết: Bảng dùng chung nằm ở MainDbContext, không có navigation chéo; service đọc dữ liệu tham chiếu Main qua IMainReferenceService (cache theo request) thay vì join. UnitOfWork.Commit lưu _mainDbContext trước rồi _dbContext, không chung transaction nên lỗi bước sau không rollback Main; phải SaveChanges đúng context (AuthController thêm LoginLogs vào main nhưng lưu _dbContext).
- Khi nào dùng: Viết query hoặc ghi dữ liệu chạm cả bảng Main lẫn bảng Stock/Ticketing.
- Bằng chứng: `src/Ticketing/BoApi/Services/Common/Interface/IMainReferenceService.cs:9`, `src/Ticketing/BoApi/Repositories/Implement/UnitOfWork.cs:33`, `src/Ticketing/BoApi/BoApi/Controllers/AuthController.cs:250` (agy đã mở); nguồn jira yt-2559
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15

## K-main-db-005 · SqsBackgroundService chạy ở mọi môi trường; seed Main DB
- Điều cần biết: SqsBackgroundService được đăng ký không theo môi trường, nên chạy BoApi local với config trỏ SQS thật sẽ tiêu thụ message của hàng đợi thật. Migration Seed của Main DB đọc DB nguồn qua MainSeed:LinkedServer, nạp Stock trước Ticketing và cộng offset ID cho bảng identity; drop bảng cũ ở DB nguồn là script tay Resources/MainDb/Drop_Moved_Tables_*.sql (mặc định @Execute = 0).
- Khi nào dùng: Trước khi chạy BoApi local trên config môi trường chung, vận hành seed hoặc drop bảng chuyển sang Main.
- Bằng chứng: `src/Ticketing/BoApi/BoApi/Program.cs:114`, `src/Ticketing/BoApi/Entities/Migrations/MainDb/20260320070500_Seed.cs:16` (agy đã mở); nguồn jira yt-2559
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
