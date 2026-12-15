# Cors

## K-cors-001 · Status 0 Unknown Error có thể là 500 thiếu header CORS
- Điều cần biết: Khi API trả 500 do exception chưa bắt mà không kèm Access-Control-Allow-Origin, trình duyệt chặn response và HttpClient phía FE chỉ thấy status 0 Unknown Error; replay request ngoài trình duyệt để thấy status thật.
- Khi nào dùng: FE báo 0 Unknown Error, nghi lỗi CORS.
- Bằng chứng: unverified: tái hiện một lần khi replay request; hành vi CORS chuẩn của trình duyệt; nguồn jira dep-331
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
