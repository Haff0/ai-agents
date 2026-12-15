# Stock replenishment

## K-stock-replenishment-001 · Vòng đời stock replenishment
- Điều cần biết: CreateStockReplenishment tự tạo StockLocation thuộc group StockReplenishments; SLPM chỉ có sau ConfirmStockReplenishment; group seed có Deleted = 1 nên DownloadStockLevel không trả stock level của group này.
- Khi nào dùng: Replenishment, trolley, stock level của location replenishment.
- Bằng chứng: `src/Stock/BoApi/Entities/Migrations/20240422083004_Seeding_StockReplenishments_StockLocationGroup.cs:22`; vòng đời theo log dep-323; nguồn jira dep-323
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
