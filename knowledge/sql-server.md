# SQL Server

## K-sql-server-001 · Unique index trên dữ liệu đã có trùng
- Điều cần biết: tạo unique index trên cột đã có dữ liệu trùng sẽ lỗi, và migration dừng ở đó. Nên kiểm trước bằng `SELECT ... GROUP BY ... HAVING COUNT(*) > 1`. Unique filtered index chỉ kiểm trùng trong tập dòng khớp điều kiện `WHERE`.
- Khi nào dùng: thêm unique index hoặc unique filtered index vào bảng đang có dữ liệu UAT hoặc production.
- Bằng chứng: https://learn.microsoft.com/sql/relational-databases/indexes/create-filtered-indexes
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-14
