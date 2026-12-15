# Knowledge inbox

Hàng đợi do `ai/tools/Add-Knowledge.ps1` ghi; routine `daily-knowledge-distill` xử lý rồi xóa mục đã xong (lịch sử nằm trong git). Không sửa tay.

## KI-20261215-001
- Tier: project; Repo: Stock; Topic: ef-migration
- Fact: Program.cs chạy Database.Migrate() cho từng DbContext, mỗi lệnh bọc catch (Exception) rỗng; migrate lỗi hay timeout thì app vẫn chạy với DB migrate dở, request đụng cột mới trả 500 body rỗng.
- When: 500 ngay sau deploy nhiều migration, Invalid column name.
- Evidence: `src/Stock/BoApi/BoApi/Program.cs:108` (subagent đã mở)
- Source: jira dep-331

## KI-20261215-002
- Tier: project; Repo: Stock; Topic: email
- Fact: EmailService.SendEmailOnlineOrder coi đơn là Collect from Bar khi Seat HOẶC Coach rỗng, không xét OrderType; KdsService dòng 127 dùng || còn dòng 270 dùng &&.
- When: Email collect from bar sai, Seat/Coach, KDS.
- Evidence: `src/Stock/BoApi/Services/Common/Implement/EmailService.cs:633`, `src/Stock/BoApi/Services/Implement/KdsService.cs:127` (subagent đã mở)
- Source: jira dep-337

## KI-20261215-003
- Tier: project; Repo: Stock; Topic: file-upload
- Fact: AmazonS3Service.UploadObject nuốt mọi exception của PutObjectAsync rồi trả HttpStatusCode == OK; FilesController.UploadFile chỉ báo Upload failed, muốn biết nguyên nhân phải thêm log.
- When: BO báo Upload failed khi upload file, S3.
- Evidence: `src/Stock/BoApi/Common/Helpers/AmazonS3Service.cs:155` (subagent đã mở)
- Source: jira dep-343

## KI-20261215-004
- Tier: project; Repo: Stock; Topic: mobile-order-rg-push
- Fact: Job PushAdvanceOrderToRGSystem không lọc Status != InProgress (job PushAdvanceMobileOrdersToRGSytem thì có), nên đơn advance mới Save có thể bị đẩy file lên SFTP/FTP rồi đánh dấu đã đẩy; giao thức theo CateringProvider và ClientName.
- When: Supplier nhận file đơn rỗng hoặc thiếu, advance order, RG push.
- Evidence: `src/Stock/BoApi/Services/Implement/OrderMobileService.cs:4216`, `:2038` (một phần đã mở)
- Source: jira rail-1631

## KI-20261215-005
- Tier: project; Repo: Stock; Topic: fob-device-sync
- Fact: DownloadStockHoldingInStockLocationOnFOB trả mọi StockLocationProductMaps Active của location, chỉ lọc Is_Fob khi FOB count type = List; chọn ngẫu nhiên N sản phẩm nằm ở app thiết bị.
- When: FOB/LOB hiện ít sản phẩm, Is_Fob.
- Evidence: unverified: log dep-323 (DeviceSyncService.cs)
- Source: jira dep-323

## KI-20261215-006
- Tier: project; Repo: Stock; Topic: stock-replenishment
- Fact: CreateStockReplenishment tự tạo StockLocation thuộc group StockReplenishments; SLPM chỉ có sau ConfirmStockReplenishment; group seed có Deleted = 1 nên DownloadStockLevel không trả stock level của group này.
- When: Replenishment, trolley, stock level của location replenishment.
- Evidence: unverified: log dep-323 (StockReplenishmentService.cs)
- Source: jira dep-323

## KI-20261215-007
- Tier: project; Repo: Stock; Topic: stock-movement-cost
- Fact: Adjustment mobile và mobile count ghi Cost/LastDeliveryCost từ payload thiết bị, BO không đổi được; sửa phía server phải tính từ StockValuation.
- When: Movement từ mobile sai cost.
- Evidence: unverified: log dep-360
- Source: jira dep-360

## KI-20261215-008
- Tier: project; Repo: Stock; Topic: localization
- Fact: Localization lưu DisplayType từ body (thiếu thì BO = 0); Export và Import chỉ xét bản ghi Active và so key phân biệt hoa thường, nên import lại có thể tạo key trùng.
- When: Key sai module, export thiếu key, import tạo key trùng.
- Evidence: unverified: log rail-1628, rail-1629
- Source: jira rail-1628
