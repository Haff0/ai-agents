# Mobile order rg push

## K-mobile-order-rg-push-001 · Job PushAdvanceOrderToRGSystem không lọc Status
- Điều cần biết: Job PushAdvanceOrderToRGSystem không lọc Status != InProgress (job PushAdvanceMobileOrdersToRGSytem thì có), nên đơn advance mới Save có thể bị đẩy file lên SFTP/FTP rồi đánh dấu đã đẩy; giao thức theo CateringProvider và ClientName.
- Khi nào dùng: Supplier nhận file đơn rỗng hoặc thiếu, advance order, RG push.
- Bằng chứng: `src/Stock/BoApi/Services/Implement/OrderMobileService.cs:2038` (có lọc status), `:4227` (filter của job advance, chưa thấy điều kiện Status); nguồn jira rail-1631
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
