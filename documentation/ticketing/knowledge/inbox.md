# Knowledge inbox

Hàng đợi do `ai/tools/Add-Knowledge.ps1` ghi; routine `daily-knowledge-distill` xử lý rồi xóa mục đã xong (lịch sử nằm trong git). Không sửa tay.

## KI-20261215-001
- Tier: project; Repo: Ticketing; Topic: main-db
- Fact: Số order sinh bằng procedure main.GenOrderNo trên Main DB (migration MainDb Add_Sp_GenOrderNo, cùng logic tickets.GenOrderNo cũ); TicketingBookingService và TicketingCustomerService gọi OrderNos.FromSqlRaw("main.GenOrderNo"). Log YT-2559 ghi Main thiếu procedure là trạng thái cũ, code hiện tại đã sửa.
- When: Lỗi sinh OrderNo, GenOrderNo, procedure sau khi tách Main DB.
- Evidence: `src/Ticketing/BoApi/Entities/Migrations/MainDb/20261130100000_Add_Sp_GenOrderNo.cs:19`, `src/Ticketing/BoApi/Services/Implement/TicketingBookingService.cs:4681` (đã mở)
- Source: jira yt-2559

## KI-20261215-002
- Tier: project; Repo: Ticketing; Topic: main-db
- Fact: Stored procedure cũ vẫn đọc bảng đã chuyển sang Main qua synonym: MainSynonymSql.CreateSynonyms (namespace Entities, internal) tạo hoặc trỏ lại synonym giữ tên cũ trỏ sang bảng Main, bỏ qua tên đang là object khác (bảng cũ chưa drop). Dùng trong migration.
- When: Report hoặc procedure lỗi invalid object sau khi tách Main DB; thêm synonym cho bảng mới chuyển.
- Evidence: `src/Ticketing/BoApi/Entities/Extensions/MainSynonymSql.cs:18` (đã mở)
- Source: jira yt-2559, yt-2616

## KI-20261215-003
- Tier: project; Repo: Ticketing; Topic: main-db
- Fact: Bảng report có DbSet số nhiều (ReportSetups, ReportFilters, ReportFilterMaps) trong ApiDbContext; ticket và QA hay gọi tên số ít; log ghi bên Ticketing bảng có tiền tố Ticketing trong schema tickets.
- When: QA không tìm thấy bảng report, tìm bảng report sau khi tách Main DB.
- Evidence: `src/Ticketing/BoApi/Entities/ApiDbContext.cs:234` (đã mở DbSet; tên bảng thật theo log, unverified)
- Source: jira yt-2610

## KI-20261215-004
- Tier: project; Repo: Ticketing; Topic: hotfix-branches
- Fact: Nhánh hotfix/<client>/* còn netcoreapp3.1, EF Core 5, chưa có Redis; không build bằng local/fast-build, cherry-pick commit dùng Redis sẽ lỗi biên dịch.
- When: Backport hoặc cherry-pick vào nhánh hotfix khách hàng.
- Evidence: unverified: log dep-348
- Source: jira dep-348
