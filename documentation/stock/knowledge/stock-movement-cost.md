# Stock movement cost

## K-stock-movement-cost-001 · Cost của adjustment và count mobile lấy từ thiết bị
- Điều cần biết: Adjustment mobile và mobile count ghi Cost/LastDeliveryCost từ payload thiết bị, BO không đổi được; sửa phía server phải tính từ StockValuation.
- Khi nào dùng: Movement từ mobile sai cost.
- Bằng chứng: `src/Stock/BoApi/Services/Implement/AdjustmentMobileService.cs:387`; `src/Stock/BoApi/Services/Implement/MobileCountService.cs:151`; nguồn jira dep-360
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
