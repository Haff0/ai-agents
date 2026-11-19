# Runbook sự cố (Plan 018)

Các runbook dưới đây bao gồm dấu hiệu → chẩn đoán → xử lý → phòng ngừa. Lệnh Docker Compose giả định đang chạy từ gốc repo; thay endpoint, port và credential theo môi trường. Không chạy lệnh xóa DB, volume hay phát lại hàng loạt trước khi phân tích ảnh hưởng và backup.

- [Worker kẹt hoặc không nhận job](worker-stalled.md)
- [Queue đầy / dead-letter queue](queue-dlq.md)
- [Hết ngân sách AI](budget-exhausted.md)
- [Postgres hoặc RabbitMQ mất kết nối](dependency-outage.md)
- [Migration lỗi / rollback](migration-rollback.md)

Bắt đầu bằng /health/live và /health/ready, log theo mốc thời gian và request ID, số lượng job/tenant ảnh hưởng. Không dán secret, token hay dữ liệu request nhạy cảm vào ticket. Sau sự cố ghi nguyên nhân, thao tác đã làm, thời gian phục hồi và cảnh báo phòng ngừa.
