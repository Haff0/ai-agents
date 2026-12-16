# documentation/ai-plans/ — Plan của chính workspace AI

Plan phát triển bộ công cụ AI của workspace này (kit `ai/`, hook, gateway, dashboard, agent), không phải plan của các dự án trong `src/`. Khác với phần còn lại của `documentation/`, git theo dõi **toàn bộ** file ở đây (`.gitignore`: `!documentation/ai-plans/**`), nên plan được commit và đẩy lên `main` như mọi thay đổi của repo gốc.

- Tên file: `NNN-kebab-name.md`, số dùng chung dãy với `documentation/plans/` và không tái sử dụng.
- Định dạng, trạng thái và cách nhấn mạnh theo [documentation/plans/README.md](../plans/README.md). Là công cụ nội bộ nên không cần overview cho khách hàng.

| # | Plan | Trạng thái |
|---|------|-----------|
| 080 | [Làm việc với nhiều agent hiệu quả hơn](080-agent-throughput.md) | done (2026-11-27) |
| 081 | [Dashboard theo dõi AI Orchestrator](081-orchestrator-runs-dashboard.md) | done (2026-12-06), chưa nghiệm thu với lượt orchestrator thật |
| 082 | [Giảm token cho mọi quy trình AI agent](082-token-diet.md) | done (2026-12-06), chưa đo lại bằng lượt tương đương |
| 083 | [Nâng cấp pipeline ghi log, định tuyến run và streaming cho Runs Dashboard](083-runs-logging-pipeline.md) | in-progress — xong code & test Phase 0–11, chờ chạy build/test |
| 084 | [Hai tầng kiến thức tự học qua mỗi thread](084-knowledge-tiers.md) | in-progress (2026-12-13), Phase 5 đo hiệu quả còn mở |
| 085 | [Bảo trì workspace định kỳ: hiệu năng, chất lượng, nâng cấp](085-scheduled-workspace-maintenance.md) | draft (2026-12-16), chờ duyệt quyền tự sửa |
