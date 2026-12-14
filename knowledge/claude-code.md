# Claude Code

## K-claude-code-001 · Hook Stop và file transcript JSONL
- Điều cần biết: Hook `Stop` của Claude Code nhận JSON qua stdin có `session_id`, `transcript_path`, `cwd`, `hook_event_name` và `stop_hook_active`. Transcript là file JSONL, mỗi dòng có `type` (`user`/`assistant`, ...) và `message.content` là chuỗi hoặc mảng phần `text`/`tool_use`/`tool_result`.
- Khi nào dùng: cần đọc lại hội thoại của phiên AI từ hook hoặc script; trích nội dung thread; viết hook Stop.
- Bằng chứng: https://docs.claude.com/en/docs/claude-code/hooks; đã chạy thử với hook ghi danh sách session và script digest đọc transcript.
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-13

## K-claude-code-002 · Hook PostToolUse có thể format lại file sau khi sửa
- Điều cần biết: hook `PostToolUse` có thể format lại file ngay sau `Edit` hoặc `Write`, và harness báo điều này trong thông báo hook. Lần `Edit` tiếp theo vào vùng đã bị format có thể lỗi vì `old_string` không còn khớp, nên đọc lại file trước.
- Khi nào dùng: sửa file trong repo có hook formatter tự chạy sau khi ghi.
- Bằng chứng: thông báo PostToolUse trong hai session 05b00787 và b069d779, ngày 2026-12-14.
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-14
