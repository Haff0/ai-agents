# Hướng dẫn cho Claude trong workspace AI

Ba file dưới đây được nạp sẵn vào mỗi phiên, không cần đọc lại bằng công cụ. Các rule khác chỉ đọc khi đúng điều kiện trong thẻ quy trình (`ai/rules/workspace-conventions.md`).

@AGENTS.md

@ai/rules/workspace-conventions.md

@documentation/lessons/LESSONS.md

Nếu một rule mâu thuẫn với `AGENTS.md` hoặc `CLAUDE.md`, ưu tiên hai file này và báo cho người dùng. `LESSONS.md`: chỉ áp dụng rule đúng phạm vi đường dẫn của nó.

Thông tin riêng của dự án (repo, remote, nhánh dev, Jira) nằm ở `ai-project/workspace.md` và `ai-project/workspace-rules.md`; không chép lại vào file này.

Riêng cho Claude: hook đăng ký trong `.claude/settings.json`; agent nằm ở `.claude/agents/` và được sinh từ `ai/agents/` (`ai/tools/Sync-Agents.ps1`), không sửa tay.
