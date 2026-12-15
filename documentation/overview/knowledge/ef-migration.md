# Ef migration

## K-ef-migration-001 · Build thường không biên dịch file migration
- Điều cần biết: Directory.Build.props và Directory.Build.targets ở gốc workspace loại mọi Migrations/**/*.cs (trừ ModelSnapshot) khỏi project Entities, nên build thường báo 0 lỗi mà không biên dịch migration; muốn kiểm compile migration phải tắt import hai file này (-p:ImportDirectoryBuildProps=false -p:ImportDirectoryBuildTargets=false).
- Khi nào dùng: Thêm hoặc sửa EF migration và cần xác nhận nó compile.
- Bằng chứng: `Directory.Build.props:6`, `Directory.Build.targets:1` (agy đã mở); nguồn jira yt-2559
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
