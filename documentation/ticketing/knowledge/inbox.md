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

## KI-20261215-005
- Tier: project; Repo: Ticketing; Topic: logging
- Fact: Ticketing bật cả UseSerilogHttpSessionsLogging(HttpSessionInfoToLog.All) lẫn SetupCustomMiddleware, đẩy query string, header, request và response body lên CloudWatch. MaskPasswords chỉ thay giá trị field JSON có tên chứa password cho đúng các route trong PasswordMaskedPaths, không che header Authorization/Cookie hay JWT trong response body.
- When: Thêm endpoint auth cần che mật khẩu trong log, rà rò dữ liệu auth trong log.
- Evidence: `src/Ticketing/BoApi/BoApi/Program.cs:26`, `src/Ticketing/BoApi/BoApi/Middlewares/ResetTheBodyStreamMiddleware.cs:70`, `src/Ticketing/BoApi/BoApi/Extensions/ApplicationBuilderExtensions.cs:58` (agy đã mở)
- Source: jira rail-1615

## KI-20261215-006
- Tier: project; Repo: Ticketing; Topic: ef-migration
- Fact: Ngoài Development, Program.cs chạy Database.Migrate() theo thứ tự ApiDbContext, TransactionDbContext, TicketingDbContext, TicketingTransactionDbContext, TicketingCustomerDbContext, MainDbContext (cuối cùng); SqlException bị bắt rỗng (comment retry nhưng không retry) nên app vẫn khởi chạy; dễ gãy nếu migration DB nguồn drop bảng mà migration MainDb cần đọc trước.
- When: Viết migration chéo giữa Stock/Ticketing và Main DB, app chạy nhưng migration không áp dụng.
- Evidence: `src/Ticketing/BoApi/BoApi/Program.cs:206` (agy đã mở)
- Source: jira yt-2558

## KI-20261215-007
- Tier: project; Repo: Ticketing; Topic: ef-migration
- Fact: TransactionDbContext và TicketingTransactionDbContext dùng MigrationsModelDiffer tùy biến bỏ FK/Index chạm bảng Main (bản Stock bỏ mọi AddForeignKey/DropForeignKey/CreateIndex), để DB sync xóa-nạp bảng Main không vướng FK. Chạy dotnet ef migrations add qua project design-time không đăng ký các differ này sẽ sinh operation khác runtime.
- When: Tạo migration cho hai Transaction DbContext, PendingModelChangesWarning, migration tự sinh DropForeignKey/CreateIndex.
- Evidence: `src/Ticketing/BoApi/BoApi/Extensions/ServiceCollectionExtensions.cs:71`, `src/Ticketing/BoApi/Entities/Infrastructure/TicketingTransactionDbMigrationsModelDiffer.cs:15` (agy đã mở)
- Source: jira yt-2558

## KI-20261215-008
- Tier: project; Repo: Ticketing; Topic: main-db
- Fact: Bảng dùng chung nằm ở MainDbContext, không có navigation chéo; service đọc dữ liệu tham chiếu Main qua IMainReferenceService (cache theo request) thay vì join. UnitOfWork.Commit lưu _mainDbContext trước rồi _dbContext, không chung transaction nên lỗi bước sau không rollback Main; phải SaveChanges đúng context (AuthController thêm LoginLogs vào main nhưng lưu _dbContext).
- When: Viết query hoặc ghi dữ liệu chạm cả bảng Main lẫn bảng Stock/Ticketing.
- Evidence: `src/Ticketing/BoApi/Services/Common/Interface/IMainReferenceService.cs:9`, `src/Ticketing/BoApi/Repositories/Implement/UnitOfWork.cs:33`, `src/Ticketing/BoApi/BoApi/Controllers/AuthController.cs:250` (agy đã mở)
- Source: jira yt-2559

## KI-20261215-009
- Tier: project; Repo: Ticketing; Topic: auth
- Fact: JWTHelper ghi sub = accountId và ClaimTypes.Name = userName; với MapInboundClaims mặc định, sub thành ClaimTypes.NameIdentifier mà UserResolverService.GetUserId và các CustomAuthorize filter đọc, GetEmailUser đọc Identity.Name. TicketingAuthController truyền chuỗi literal Settings.DEFAULT_AZURE_AD_ROLE làm role (bug sẵn có).
- When: Lỗi 401 sau đăng nhập, sửa filter phân quyền, đăng nhập Azure AD (bearer2).
- Evidence: `src/Ticketing/BoApi/DTOs/Helpers/JWTHelper.cs:15`, `src/Ticketing/BoApi/Common/Helpers/UserResolverService.cs:18`, `src/Ticketing/BoApi/BoApi/Controllers/TicketingAuthController.cs:528` (agy đã mở)
- Source: jira yt-2559

## KI-20261215-010
- Tier: project; Repo: Ticketing; Topic: main-db
- Fact: SqsBackgroundService được đăng ký không theo môi trường, nên chạy BoApi local với config trỏ SQS thật sẽ tiêu thụ message của hàng đợi thật. Migration Seed của Main DB đọc DB nguồn qua MainSeed:LinkedServer, nạp Stock trước Ticketing và cộng offset ID cho bảng identity; drop bảng cũ ở DB nguồn là script tay Resources/MainDb/Drop_Moved_Tables_*.sql (mặc định @Execute = 0).
- When: Trước khi chạy BoApi local trên config môi trường chung, vận hành seed hoặc drop bảng chuyển sang Main.
- Evidence: `src/Ticketing/BoApi/BoApi/Program.cs:114`, `src/Ticketing/BoApi/Entities/Migrations/MainDb/20260320070500_Seed.cs:16` (agy đã mở)
- Source: jira yt-2559
