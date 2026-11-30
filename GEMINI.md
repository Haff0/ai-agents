# Hướng dẫn cho Antigravity (agy)

Mọi AI agent làm việc trong repo này: đọc `ai/rules/workspace-conventions.md` (thẻ quy trình, luôn đọc), rồi chỉ đọc file khác khi đúng điều kiện trong bảng của nó (`ai/README.md` là mục lục đầy đủ, chỉ cần khi sửa `ai/`). Ngoài ra đọc `AGENTS.md` và `documentation/lessons/LESSONS.md` ở thư mục gốc.

Antigravity (`agy`) đọc file này và `AGENTS.md` làm quy tắc, và skill ở `.agents/skills/`. Nó không có định dạng subagent nên `ai/tools/Sync-Agents.ps1` không sinh agent cho nó.

Gọi chéo sang AI khác chỉ khi người dùng yêu cầu rõ, và theo `ai/rules/agent-usage.md`. Muốn hỏi Claude thì chỉ dùng `pwsh -NoProfile -File ai/tools/ask-ai.ps1 -Target claude -PromptFile <file>` (chỉ đọc; lời gọi lồng nhau bị từ chối), không tự chạy `claude`.
