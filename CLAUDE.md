# Hướng dẫn cho Claude trong workspace AI

Ba file dưới đây được nạp sẵn mỗi phiên, không cần đọc lại bằng công cụ. Rule khác chỉ đọc khi đúng điều kiện trong `ai/rules/workspace-conventions.md`. Mâu thuẫn rule thì `AGENTS.md` và file này thắng; báo người dùng.

@AGENTS.md

@ai/rules/workspace-conventions.md

@documentation/lessons/LESSONS.md

Thông tin riêng của dự án (repo, remote, nhánh dev, Jira): `ai-project/workspace.md`, `ai-project/workspace-rules.md`. Riêng cho Claude: hook ở `.claude/settings.json`; `.claude/agents/` sinh từ `ai/agents/` (`ai/tools/Sync-Agents.ps1`), không sửa tay.
