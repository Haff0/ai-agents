# Hướng dẫn cho GitHub Copilot

Mọi AI agent làm việc trong repo này: đọc `ai/rules/workspace-conventions.md` (thẻ quy trình, luôn đọc), rồi chỉ đọc file khác khi đúng điều kiện trong bảng của nó (`ai/README.md` là mục lục đầy đủ, chỉ cần khi sửa `ai/`). Ngoài ra đọc `AGENTS.md` và `documentation/lessons/LESSONS.md` ở thư mục gốc.

Toàn bộ skills dùng chung đều nằm tại `ai/skills/` (skill riêng của dự án ở `ai-project/skills/`). Các thư mục `.claude/skills/`, `.agents/skills/`, `.github/skills/`, `.opencode/skills/` chỉ chứa file redirect để đảm bảo tool discovery theo convention riêng của từng tool.

Agent của Copilot được sinh vào `.github/agents/` từ `ai/agents/` (xem `ai/agents/README.md`); không sửa tay.
