# Triển khai AI-Tool-Management trên máy

Bộ hướng dẫn cho [plan 044](../plans/044-local-deployment-all-features.md), soạn từ source ngày 2026-10-21. **Chưa chạy deployment trong tác vụ viết tài liệu.** Những file override/launcher được plan đề xuất chưa phải công cụ có sẵn. Các bước dưới đây dùng lệnh hiện có; phần cần implementation được đánh dấu rõ.

## Đọc và thực hiện theo thứ tự

| Bước | File | Kết quả cần có |
|---|---|---|
| 1 | [Chuẩn bị](01-prerequisites.md) | Máy, tool, port, Docker context, revision và tài nguyên được ghi lại |
| 2 | [Cấu hình](02-configuration.md) | File env riêng, auth và tenant đúng, model/CLI được chọn |
| 3 | [Khởi chạy](03-startup.md) | DB migrate, API ready, Worker qua startup guards |
| 4 | [Ma trận tính năng](04-feature-matrix.md) | Biết feature nào có code, cần bật gì và kiểm thế nào |
| 5 | [Tích hợp](05-integrations.md) | Vector/AI/chat/Git/issue/webhook được bật từng nhóm |
| 6 | [Vận hành](06-operations.md) | Có quy trình dừng, restart, backup, restore và xử lý lỗi |
| 7 | [Kiểm chứng](07-verification.md) | Có bằng chứng cho mỗi feature, phần bị chặn được ghi cụ thể |

## Chọn cách chạy

- **Hybrid:** PostgreSQL/Redis/RabbitMQ trong Docker, API/Worker trên Windows. Phù hợp thiết lập, debug, tận dụng CLI trên máy. Phải nạp env cho cả hai process. Docker sandbox cần xác minh Windows path/mount; JobObject có giới hạn riêng.
- **Compose:** app cùng hạ tầng trong container. CLI đăng nhập trên Windows không tự xuất hiện trong container. Cần nối auth, feature config, sandbox và persistent volumes qua override; compose gốc chưa bao phủ mọi integration.

Mục tiêu “tất cả tính năng hiện tại” là mọi luồng có implementation có hướng dẫn, cấu hình và kết quả kiểm chứng. Dashboard nghiệp vụ chưa code hoặc model-routing thuộc plan chưa triển khai được ghi thành gap. Không tính feature disabled hoặc dependency `not configured` là hoạt động.

Tài liệu này không cấp quyền gửi tin vào Rocket, tạo PR hoặc gọi webhook ngoài đích đã được chỉ định. Khi triển khai, xác định repo/phòng thử và budget trước khi chạy các lệnh tạo side effect. Local deployment không đồng nghĩa release production: xem [release gate](../release-deployment.md) và [plan 043](../plans/043-live-acceptance-verification.md).
