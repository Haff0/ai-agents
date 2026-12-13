# Knowledge inbox

## KI-20261213-001
- Tier: general; Repo: -; Topic: ef-core
- Fact: AsNoTracking giảm chi phí theo dõi cho query chỉ đọc
- When: hiệu năng
- Evidence: docs
- Source: test

## KI-20261213-002
- Tier: general; Repo: -; Topic: claude-code
- Fact: Hook Stop của Claude Code nhận JSON qua stdin có session_id, transcript_path, cwd và stop_hook_active; transcript là file JSONL, mỗi dòng có type (user/assistant) và message.content (chuỗi hoặc mảng phần text/tool_use/tool_result).
- When: cần đọc lại hội thoại của phiên AI từ hook hoặc script; trích nội dung thread
- Evidence: https://docs.claude.com/en/docs/claude-code/hooks; đã chạy thử với hook ghi sessions.jsonl và script digest
- Source: plan 083
