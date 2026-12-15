# Knowledge inbox

Hàng đợi do `ai/tools/Add-Knowledge.ps1` ghi; routine `daily-knowledge-distill` xử lý rồi xóa mục đã xong (lịch sử nằm trong git). Không sửa tay.

## KI-20261215-001
- Tier: project; Repo: Partner; Topic: main-db
- Fact: Sau khi tách Main DB, Partner đọc các bảng đã chuyển sang main (SaleChannels, PriceLevels, Taxes, Countries) qua TicketingDbContext sẽ trả 500; cách sửa là dùng MainDbContext (MainConnection) với entity Main riêng.
- When: Partner Portal 500, SaleChannels, MainConnection.
- Evidence: unverified: log yt-2617, PR có thể chưa merge
- Source: jira yt-2617
