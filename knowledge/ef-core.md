# EF Core

## K-ef-core-001 · Query không thấy entity mới Add khi chưa SaveChanges
- Điều cần biết: Truy vấn LINQ trên DbSet chạy xuống database nên không trả về entity đang ở trạng thái Added (chưa SaveChanges). Bước sau trong cùng đơn vị công việc phải nhận chính đối tượng đó qua tham số, hoặc tra `DbSet.Local` / `Find` (tra theo khóa, có xét change tracker).
- Khi nào dùng: tạo dòng còn thiếu rồi đồng bộ sang bản ghi liên quan trước SaveChanges; query trả null dù vừa Add.
- Bằng chứng: https://learn.microsoft.com/ef/core/change-tracking/entity-entries
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-28
