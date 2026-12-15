# Deployment config

## K-deployment-config-001 · Key appsettings mới không tự lên server
- Điều cần biết: Pipeline xóa appsettings.json khỏi bản publish, nên key cấu hình mới phải thêm tay vào config từng server.
- Khi nào dùng: Thêm key cấu hình mới, tính năng chạy local nhưng không chạy trên UAT.
- Bằng chứng: `src/Membership/bitbucket-pipelines.yml:32`; nguồn jira ys-12529
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
