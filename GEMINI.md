# Hướng dẫn cho Gemini

Mọi AI agent làm việc trong repo này phải đọc `ai/README.md` rồi đọc và tuân theo toàn bộ file trong `ai/rules/`. Ngoài ra đọc `AGENTS.md`, `CLAUDE.md` và `documentation/lessons/LESSONS.md` ở thư mục gốc.

Gọi chéo sang AI khác chỉ khi người dùng yêu cầu rõ, và theo `ai/rules/agent-usage.md`. Muốn hỏi Claude thì chỉ dùng `pwsh -NoProfile -File ai/tools/ask-ai.ps1 -Target claude -PromptFile <file>` (chỉ đọc; lời gọi lồng nhau bị từ chối), không tự chạy `claude`.
