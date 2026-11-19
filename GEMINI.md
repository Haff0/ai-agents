# Hướng dẫn cho Gemini

Mọi AI agent làm việc trong repo này: đọc `ai/README.md`, đọc `ai/rules/workspace-conventions.md` (luôn đọc), rồi chỉ đọc các rule khác trong `ai/rules/` đúng với việc đang làm (mục lục và phạm vi ở `ai/README.md`). Ngoài ra đọc `AGENTS.md` và `documentation/lessons/LESSONS.md` ở thư mục gốc.

Agent của Gemini được sinh vào `.gemini/agents/` từ `ai/agents/` (xem `ai/agents/README.md`); không sửa tay.

Gọi chéo sang AI khác chỉ khi người dùng yêu cầu rõ, và theo `ai/rules/agent-usage.md`. Muốn hỏi Claude thì chỉ dùng `pwsh -NoProfile -File ai/tools/ask-ai.ps1 -Target claude -PromptFile <file>` (chỉ đọc; lời gọi lồng nhau bị từ chối), không tự chạy `claude`.
