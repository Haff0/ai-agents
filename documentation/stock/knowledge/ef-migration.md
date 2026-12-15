# Ef migration

## K-ef-migration-001 · Lỗi Database.Migrate() lúc khởi động bị nuốt
- Điều cần biết: Program.cs chạy Database.Migrate() cho từng DbContext, mỗi lệnh bọc catch (Exception) rỗng; migrate lỗi hay timeout thì app vẫn chạy với DB migrate dở, request đụng cột mới trả 500 body rỗng.
- Khi nào dùng: 500 ngay sau deploy nhiều migration, Invalid column name.
- Bằng chứng: `src/Stock/BoApi/BoApi/Program.cs:108` (subagent đã mở); nguồn jira dep-331
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
