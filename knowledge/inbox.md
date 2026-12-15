# Knowledge inbox

Hàng đợi do `ai/tools/Add-Knowledge.ps1` ghi; routine `daily-knowledge-distill` xử lý rồi xóa mục đã xong (lịch sử nằm trong git). Không sửa tay.

## KI-20261215-001
- Tier: general; Repo: -; Topic: cors
- Fact: Khi API trả 500 do exception chưa bắt mà không kèm Access-Control-Allow-Origin, trình duyệt chặn response và HttpClient phía FE chỉ thấy status 0 Unknown Error; replay request ngoài trình duyệt để thấy status thật.
- When: FE báo 0 Unknown Error, nghi lỗi CORS.
- Evidence: unverified: tái hiện một lần khi replay request; hành vi CORS chuẩn của trình duyệt
- Source: jira dep-331
