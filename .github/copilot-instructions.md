# Hướng dẫn cho GitHub Copilot

Mọi AI agent làm việc trong repo này: đọc `ai/README.md`, đọc `ai/rules/workspace-conventions.md` (luôn đọc), rồi chỉ đọc các rule khác trong `ai/rules/` đúng với việc đang làm (mục lục và phạm vi ở `ai/README.md`). Ngoài ra đọc `AGENTS.md` và `documentation/lessons/LESSONS.md` ở thư mục gốc.

Toàn bộ skills dùng chung đều nằm tại `ai/skills/` (skill riêng của dự án ở `ai-project/skills/`). Các thư mục `.claude/skills/`, `.agents/skills/`, `.github/skills/`, `.opencode/skills/` chỉ chứa file redirect để đảm bảo tool discovery theo convention riêng của từng tool.

Agent của Copilot được sinh vào `.github/agents/` từ `ai/agents/` (xem `ai/agents/README.md`); không sửa tay.
