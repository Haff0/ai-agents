# Hướng dẫn cho Antigravity (agy)

Mọi AI agent làm việc trong repo này: đọc `ai/README.md`, đọc `ai/rules/workspace-conventions.md` (luôn đọc), rồi chỉ đọc các rule khác trong `ai/rules/` đúng với việc đang làm (mục lục và phạm vi ở `ai/README.md`). Ngoài ra đọc `AGENTS.md` và `documentation/lessons/LESSONS.md` ở thư mục gốc.

Antigravity (`agy`) đọc file này và `AGENTS.md` làm quy tắc, và skill ở `.agents/skills/`. Nó không có định dạng subagent nên `ai/tools/Sync-Agents.ps1` không sinh agent cho nó.

Gọi chéo sang AI khác chỉ khi người dùng yêu cầu rõ, và theo `ai/rules/agent-usage.md`. Muốn hỏi Claude thì chỉ dùng `pwsh -NoProfile -File ai/tools/ask-ai.ps1 -Target claude -PromptFile <file>` (chỉ đọc; lời gọi lồng nhau bị từ chối), không tự chạy `claude`.
