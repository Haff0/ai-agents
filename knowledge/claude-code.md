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

## K-claude-code-003 · Scheduled task cục bộ của app desktop
- Điều cần biết: scheduled task cục bộ của Claude desktop chỉ chạy khi app đang mở và máy thức; lượt bị lỡ chạy khi mở lại app nếu chưa trễ quá 7 ngày; giờ chạy có độ trễ ngẫu nhiên tối đa khoảng 15 phút. `list_scheduled_tasks` không liệt kê task chạy trên cloud.
- Khi nào dùng: lên lịch routine hằng ngày bằng app, routine không chạy đúng giờ hoặc không thấy trong danh sách.
- Bằng chứng: kết quả tool `create_scheduled_task` trong session eab3748e; chưa đối chiếu doc chính thức.
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-14

## K-claude-code-004 · Rule ask/deny cho Bash làm run_in_terminal hỏi quyền mọi lệnh
- Điều cần biết: Trên Claude desktop (tab Code, auto mode), chỉ cần project settings có một rule ask hoặc deny cho Bash thì `run_in_terminal` hỏi quyền với mọi lệnh, kể cả lệnh không khớp; thêm allow không tắt được (theo issue còn mở lúc ghi).
- Khi nào dùng: hộp thoại "Allow Claude to run a command in your terminal", muốn auto allow lệnh terminal.
- Bằng chứng: https://github.com/anthropics/claude-code/issues/107177 (báo trên macOS; một comment báo trên Windows); routine chưa mở lại issue.
- Độ tin cậy: suy luận
- Số lần gặp: 1 · Kiểm tra lần cuối: 2026-12-31
