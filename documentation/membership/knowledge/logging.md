# Logging

## K-logging-001 · LogMiddleware có thể ghi nguyên request body
- Điều cần biết: LogMiddleware đọc Request.Form với POST JSON sẽ ném lỗi; nhánh catch ghi LogError kèm nguyên request body, nên dữ liệu nhạy cảm (password của ResetPassword) có thể lên log.
- Khi nào dùng: Che dữ liệu nhạy cảm trong log, log request body.
- Bằng chứng: `src/Membership/BoApi/BoApi/Middlewares/LogMiddleware.cs:33`, `:44` (đã mở); nguồn jira rail-1615
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-15
