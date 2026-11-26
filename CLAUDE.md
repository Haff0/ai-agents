# Hướng dẫn cho Claude trong workspace AI

Trước khi làm bất kỳ việc gì trong thư mục này, hãy đọc và tuân theo:

- `AGENTS.md`: quy tắc làm việc cục bộ, cách dùng thư mục `worktree`, và các ràng buộc khi thao tác git (gồm git của repo gốc workspace và ngoại lệ "ai").
- `ai/README.md`, rồi `ai/rules/workspace-conventions.md` (luôn đọc: ngôn ngữ trả lời, commit không attribution, Jira task, ghi lỗi agent), rồi chỉ các rule khác trong `ai/rules/` đúng với việc đang làm. Nếu một rule mâu thuẫn với `AGENTS.md` hoặc `CLAUDE.md`, ưu tiên hai file này và báo cho người dùng.
- `documentation/lessons/LESSONS.md`: các rule rút ra từ lỗi trước đây. Chỉ áp dụng rule đúng phạm vi đường dẫn của nó.

Thông tin riêng của dự án (repo, remote, nhánh dev, Jira) nằm ở `ai-project/workspace.md` và `ai-project/workspace-rules.md`; không chép lại vào file này. Skill git-conventions và jira-task: xem `ai/rules/workspace-conventions.md`.

Riêng cho Claude: hook đăng ký trong `.claude/settings.json`; agent nằm ở `.claude/agents/` và được sinh từ `ai/agents/` (`ai/tools/Sync-Agents.ps1`), không sửa tay.
