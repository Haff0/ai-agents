# Claude Code

## K-claude-code-001 · Hook Stop và file transcript JSONL
- Điều cần biết: Hook `Stop` của Claude Code nhận JSON qua stdin có `session_id`, `transcript_path`, `cwd`, `hook_event_name` và `stop_hook_active`. Transcript là file JSONL, mỗi dòng có `type` (`user`/`assistant`, ...) và `message.content` là chuỗi hoặc mảng phần `text`/`tool_use`/`tool_result`.
- Khi nào dùng: cần đọc lại hội thoại của phiên AI từ hook hoặc script; trích nội dung thread; viết hook Stop.
- Bằng chứng: https://docs.claude.com/en/docs/claude-code/hooks; đã chạy thử với hook ghi danh sách session và script digest đọc transcript.
- Độ tin cậy: đã xác minh
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-13
