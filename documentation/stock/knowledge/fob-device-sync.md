# Fob device sync

## K-fob-device-sync-001 · FOB trên thiết bị: BoApi trả toàn bộ hàng của location
- Điều cần biết: DownloadStockHoldingInStockLocationOnFOB trả mọi StockLocationProductMaps Active của location, chỉ lọc Is_Fob khi FOB count type = List; chọn ngẫu nhiên N sản phẩm nằm ở app thiết bị.
- Khi nào dùng: FOB/LOB hiện ít sản phẩm, Is_Fob.
- Bằng chứng: `src/Stock/BoApi/Services/Implement/DeviceSyncService.cs:1869`, `:1900`; nguồn jira dep-323
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
