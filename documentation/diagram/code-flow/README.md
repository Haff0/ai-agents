# Code flow: đường đi qua các hàm

## Triển khai trên máy

| # | Luồng | Plan | Điểm vào |
|---|---|---|---|
| 17 | [Local startup và điểm chặn consumer](17-local-startup.md) (as-is và thiết kế to-be) | 044 | `scripts/run-local.ps1`, API/Worker `Program`; `scripts/local/*` đề xuất |
| 18 | [Theo dõi tài nguyên máy `/health/system`](18-system-resource-monitoring.md) (as-is từ code chưa commit) | 049 | `SystemMetricsSampler`, `WorkerHealthClient`, `WorkerHealthServer` |

Mỗi file mô tả một luồng nghiệp vụ ở mức tên class và hàm, kèm số dòng tại thời điểm đọc (có thể lệch sau khi code đổi).
Khác với [thư mục cha](../README.md) (workflow theo nghiệp vụ), thư mục này bám theo lời gọi hàm.

Quy ước: đường dẫn tính từ `src/`. Câu nào ghi "suy ra" hoặc "chưa đọc" là chỗ tôi không đọc trực tiếp thân hàm.

| # | Luồng | Điểm vào |
|---|-------|----------|
| 01 | [Tạo WorkRequest, Outbox tới RabbitMQ](01-create-work-request.md) | `WorkRequestsController.Create` |
| 02 | [Worker nhận message và chạy](02-worker-consume-and-run.md) | `RabbitEventConsumer.OnMessageAsync` |
| 03 | [Một lần chạy AI CLI trong executor](03-cli-executor-run-attempt.md) | `CliWorkRequestExecutor.ExecuteAsync` |
| 04 | [Huỷ và chạy lại](04-cancel-retry.md) | `WorkRequestsController.Cancel`, `Retry` |
| 05 | [Dispatch nhiều package](05-dispatch.md) | `DispatchCommand.RunAsync` |
| 06 | [Phê duyệt](06-approval.md) | `ApprovalsController`, `EfApprovalService` |
| 07 | [Vòng lặp tự sửa](07-repair-loop.md) | `RepairLoop.RunAsync` |
| 08 | [Lịch định kỳ](08-schedule-fire.md) | `ScheduleHostedService.RunOnceAsync` |
| 09 | [Nạp issue](09-issue-intake.md) | `IssueWebhooksController.Accept`, `IssueIntakeProcessor.ProcessOnceAsync` |
| 10 | [Plan preview](10-plan-preview.md) | `PlanPreviewController.Preview` |
| 11 | [CLI `aitask`](11-aitask-cli.md) | `SubmitCommand`, `CliHost`, `AitaskClient` |
| 12 | [Chỉ mục và ngữ cảnh](12-index-and-context.md) | `IndexController.Create`, `IndexRefresher.EnsureFreshAsync` |
| 13 | [Bản đồ endpoint](13-api-endpoint-map.md) | mọi controller |
| 14 | [Nghiệm thu thực tế (thiết kế, chưa có code)](14-live-acceptance.md) | `WorkerKillAndRecover.RunAsync` (đề xuất) |
| 15 | [Laya làm triage chính (to-be, chưa có code)](15-laya-primary-triage.md) | `AddComplexityRouting`, `LayaComplexityTriage.TriageAsync` (đề xuất) |
| 16 | [Nhập case đánh giá (to-be, chưa có code)](16-external-eval-import.md) | `EvalCaseImporter.ImportAsync` (đề xuất) |
| 17 | [Lệnh shell của AI qua WezTerm (đã có code)](17-wezterm-ai-shell-audit.md) | `Invoke-ShellAudit`, `Get-AiShellPane`, `Invoke-InAiShell.ps1` |
| 18 | [Theo dõi tài nguyên máy `/health/system` (as-is, code chưa commit)](18-system-resource-monitoring.md) | `SystemMetricsSampler.Sample`, `WorkerHealthClient.GetAsync` |
| 19 | [Web dashboard Angular và dispatch report (đã đối chiếu với code, chưa chạy thật)](19-web-dashboard.md) | `SessionService`, `apiKeyInterceptor`, `SseService.stream`, `DispatchReportsController.Get` |
| 20 | [Haff chọn backend AI HTTP hoặc CLI (Phase 1–3 có code/test local, Worker image pending)](20-rocket-chat-ai-backend.md) | `ChatOrchestrator.ProcessTurnAsync`, `ISupporterResponder.RespondAsync` (plan 051) |

## Bức tranh tổng

```mermaid
%%{init: {"theme": "base", "themeVariables": {"fontFamily": "Inter, Segoe UI, sans-serif", "background": "transparent", "lineColor": "#94a3b8", "textColor": "#cfdcf7", "primaryTextColor": "#cfdcf7", "edgeLabelBackground": "transparent", "labelBackground": "transparent", "clusterBkg": "transparent", "clusterBorder": "#64748b", "titleColor": "#cbd5e1"}}}%%
flowchart LR
    CLI["aitask CLI<br/>11"] --> API["Hrm.Api<br/>13, 01"]
    API --> DB[("PostgreSQL<br/>entity + Outbox")]
    DB --> OB["OutboxDispatcher<br/>01"]
    OB --> MQ[("RabbitMQ")]
    MQ --> WK["Hrm.Worker<br/>02"]
    WK --> EX["CliWorkRequestExecutor<br/>03"]
    EX --> AI["AI CLI trong sandbox"]
    EX --> AP["Approval<br/>06"]
    EX --> RP["Repair loop<br/>07"]
    SC["Schedule<br/>08"] --> DB
    IS["Issue intake<br/>09"] --> API
    API --> PV["Plan preview<br/>10"]
    EX --> IDX["Index/context<br/>12"]

    classDef client fill:#22d3ee1a,stroke:#22d3ee,stroke-width:2px,color:#22d3ee
    classDef api fill:#2dd4bf1a,stroke:#2dd4bf,stroke-width:2px,color:#2dd4bf
    classDef data fill:#a78bfa1a,stroke:#a78bfa,stroke-width:2px,color:#a78bfa
    classDef worker fill:#fbbf241a,stroke:#fbbf24,stroke-width:2px,color:#fbbf24
    class CLI client
    class API api
    class DB,OB,MQ data
    class WK,EX,AI,AP,RP,SC,IS,PV,IDX worker
```

> **Màu:** 🔵 client/điểm vào · 🟢 API · 🟣 lưu trữ/hàng đợi · 🟡 xử lý
