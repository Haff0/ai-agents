# Main db

## K-main-db-001 · Partner đọc bảng đã chuyển sang Main
- Điều cần biết: Sau khi tách Main DB, Partner đọc các bảng đã chuyển sang main (SaleChannels, PriceLevels, Taxes, Countries) qua TicketingDbContext sẽ trả 500; cách sửa là dùng MainDbContext (MainConnection) với entity Main riêng.
- Khi nào dùng: Partner Portal 500, SaleChannels, MainConnection.
- Bằng chứng: `src/Partner/Data Access/ECR.Partner.DataAccess/Context/MainDbContext.cs:6`; `src/Partner/Data Access/ECR.Partner.DataAccess/EventDAL.cs:170` (vẫn đọc `_ticketingContext.SaleChannels`); nguồn jira yt-2617
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
