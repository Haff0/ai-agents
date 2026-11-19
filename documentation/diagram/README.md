# Diagram workflow của hệ thống

Sơ đồ Mermaid, xem được trên GitHub hoặc VS Code (Markdown Preview Mermaid Support).

## Triển khai trên máy

| # | Workflow | Plan | Code flow |
|---|---|---|---|
| 22 | [Triển khai trên máy, as-is/to-be](22-local-deployment.md) (thiết kế, chưa triển khai) | 044 | [17 — Local startup](code-flow/17-local-startup.md) |

- **Chuẩn màu Mermaid cho nền tối**: [README-mermaid-style.md](README-mermaid-style.md). Đọc trước khi vẽ diagram mới. Mục 10 của file này quy định nhãn trên mũi tên, làm nổi luồng chính và chú thích đường; áp dụng cho mọi diagram trong `documentation/`.
- **Workflow theo nghiệp vụ**: các file `NN-*.md` ở thư mục này.
- **Đường đi qua hàm trong code**: thư mục [code-flow/](code-flow/README.md).

Các sơ đồ được vẽ từ việc đọc code và tài liệu, chưa chạy hệ thống. Chỗ nào chưa đọc thân hàm hoặc phải suy ra, file có ghi chú ngay bên dưới sơ đồ.

## Workflow runtime của sản phẩm

| # | Workflow | Plan | Đường đi qua hàm |
|---|----------|------|------------------|
| 00 | [CLI `aitask` ↔ hệ thống](aitask-workflow.md) | 008 | [code-flow/11](code-flow/11-aitask-cli.md) |
| 01 | [Vòng đời WorkRequest](01-workrequest-lifecycle.md) | 001, 006 | [01](code-flow/01-create-work-request.md), [02](code-flow/02-worker-consume-and-run.md), [03](code-flow/03-cli-executor-run-attempt.md), [04](code-flow/04-cancel-retry.md) |
| 02 | [Chọn model theo độ phức tạp](02-complexity-routing.md) | 002, 042 | [03](code-flow/03-cli-executor-run-attempt.md) |
| 03 | [Multi-agent dispatch](03-multi-agent-dispatch.md) | 003 | [05](code-flow/05-dispatch.md) |
| 04 | [Cổng phê duyệt](04-human-approval-gate.md) | 021 | [06](code-flow/06-approval.md) |
| 05 | [Vòng lặp tự sửa lỗi](05-self-repair-loop.md) | 028 | [07](code-flow/07-repair-loop.md) |
| 06 | [Plan preview (dry-run)](06-plan-preview.md) | 032 | [10](code-flow/10-plan-preview.md) |
| 07 | [Nạp issue từ tracker](07-issue-intake.md) | 029 | [09](code-flow/09-issue-intake.md) |
| 08 | [Đẩy nhánh và mở PR](08-git-pr-publish.md) | 011, 036 | [03](code-flow/03-cli-executor-run-attempt.md) |
| 09 | [Tác vụ định kỳ](09-scheduled-maintenance.md) | 033 | [08](code-flow/08-schedule-fire.md) |
| 10 | [Chỉ mục mã nguồn và ngữ cảnh](10-code-index.md) | 010, 041 | [12](code-flow/12-index-and-context.md) |
| 11 | [Thông báo và webhook](11-notifications.md) | 020 | |
| 12 | [Độ tin cậy hàng đợi](12-messaging-reliability.md) | 013 | [01](code-flow/01-create-work-request.md), [02](code-flow/02-worker-consume-and-run.md) |
| 13 | [Chịu lỗi nhà cung cấp AI](13-provider-resilience.md) | 026 | [03](code-flow/03-cli-executor-run-attempt.md) |
| 14 | [Dịch vụ nền](14-background-services.md) | 012, 017, 018, 025 | |
| 18 | [Haff supporter trên Rocket.Chat](18-rocket-chat-haff.md) (mục 1–7 vẽ từ plan 040; mục 8: bộ chọn HTTP/CLI, NoTools và guard có code/test local; nghiệm thu Worker image pending) | 040, 051 | [20](code-flow/20-rocket-chat-ai-backend.md) |
| 25 | [Tenant và project](25-tenant-project.md) | 015 | |
| 26 | [Web dashboard Angular và dispatch report](26-web-dashboard.md) (đã đối chiếu với code, chưa chạy thật) | 009 | [19](code-flow/19-web-dashboard.md) |

## Quy trình phát triển và CI

| # | Workflow |
|---|----------|
| 15 | [CI/CD (GitHub Actions)](15-ci-cd.md) |
| 16 | [Workflow của agent (`.agents/workflows`)](16-agent-workflows.md) |
| 17 | [Quy trình xử lý task Jira và plan](17-task-workflow.md) |
| 19 | [Nghiệm thu thực tế tổng hợp](19-live-acceptance.md) (plan 043, thiết kế chưa có code) |
| 20 | [Laya làm triage chính](20-laya-primary-triage.md) (plan 045, to-be chưa có code; as-is là shadow mode) |
| 21 | [Nhập case đánh giá từ benchmark bên ngoài](21-external-eval-import.md) (plan 046, thiết kế chưa có code) |
| 22 | [Kiểm soát lệnh shell của AI qua WezTerm](22-wezterm-ai-shell-audit.md) (plan 047, đã có code; thiết kế đối chiếu với code, nghiệm thu khởi động lại WezTerm chưa chạy) |
| 23 | [Theo dõi tài nguyên máy (API + Worker)](23-system-resource-monitoring.md) (plan 049, as-is từ code chưa commit) |
| 24 | [Quy trình chốt hướng giao diện web](24-web-ui-direction.md) (plan 050, thiết kế) |

## Vấn đề phát hiện khi đọc code

- **Index job có thể không bao giờ chạy**: `IndexJobService.EnqueueAsync` ghi `IndexJobRequestedEvent` vào outbox, nhưng trong `src/` tôi
  không thấy nơi nào nhận event và gọi `IndexJobRunner.RunAsync`. Chi tiết ở [10-code-index](10-code-index.md#phát-hiện-cần-xác-minh).
  Chưa xác nhận bằng chạy thật.
