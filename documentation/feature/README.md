# Tổng quan tính năng AI-Tool-Management (HRM)

> Tài liệu này dành cho người **mới vào hoặc đang rối** với hệ thống. Nó không thay thế `documentation/plans/` hay các tài liệu chi tiết; nó trả lời ba câu: *hệ thống làm gì*, *gồm những khối nào*, và *tính năng nào đã có thật*.
>
> Tổng hợp từ `documentation/plans/README.md` (50 plan), `documentation/local-deployment/04-feature-matrix.md`, code trong `src/` và `libs/ConnectAI` tại `origin/main` commit `5e73e30` (2026-10-23). Khi plan đổi, sửa lại mục [Trạng thái](#5-trạng-thái-tính-năng-cái-gì-có-thật).

---

## 1. Một câu để nhớ

**Bạn giao một việc lập trình bằng lời → hệ thống chọn AI phù hợp → cho AI làm trong "phòng kín" → kiểm tra kết quả → trả kết quả hoặc mở Pull Request.**

Hệ thống **không tự viết code**. Nó là "xưởng điều phối" cho các AI CLI có sẵn (`claude`, `codex`, `gemini`, `aider`, `amazon-q`, `ollama`, `llm`): quyết định *ai làm*, *làm ở đâu*, *được phép đụng vào gì*, *tốn bao nhiêu tiền*, và *ai duyệt*.

### Ví dụ đời thường

Hãy hình dung một **công ty nhận thầu sửa nhà**:

| Trong công ty | Trong hệ thống | Thành phần |
|---|---|---|
| Quầy lễ tân nhận yêu cầu | API nhận `WorkRequest` | `Hrm.Api` |
| Điện thoại gọi lễ tân | Công cụ dòng lệnh `aitask` | `Hrm.Cli` |
| Sổ giao việc + bảng phân công | Database + hàng đợi | PostgreSQL + RabbitMQ |
| Đội thợ | Worker chạy AI CLI | `Hrm.Worker` |
| Quản đốc xem việc khó hay dễ để chọn thợ | Planner + Complexity Router (tier T0–T4) | `Routing`, `prompts/planner` |
| Phòng thi công kín, chỉ có đồ nghề cần thiết | Sandbox (Docker / Bubblewrap / JobObject) | `Infrastructure/Sandbox` |
| Kiểm định viên | Guardrail, quét secret, chạy build/test, reviewer | `Guardrails`, `Security`, `Validation` |
| Chủ nhà ký duyệt trước khi làm | Cổng phê duyệt của con người | `ApprovalsController` |
| Kế toán | Theo dõi chi phí, ngân sách | `CostController`, `Cost` |
| Tổng thầu chia công trình lớn cho nhiều đội | Engineering Director + `dispatch` | `director/`, `hrm-worker dispatch` |
| Tổng đài kết nối mọi nhà cung cấp | Thư viện kết nối AI | `libs/ConnectAI` |

---

## 2. Các khối của hệ thống

| Project / thư mục | Vai trò | Ghi chú |
|---|---|---|
| `src/Hrm.Api` | Web API (cổng vào). Xác thực bằng header `X-Api-Key`, có scope theo quyền. | Có 2 trang web tĩnh: `/ui/health.html`, `/ui/system.html` |
| `src/Hrm.Worker` | Tiến trình nền: nhận việc từ RabbitMQ, chạy AI CLI, chạy các dịch vụ định kỳ. Có lệnh riêng `hrm-worker dispatch`. | Có thể chạy nhiều Worker song song |
| `src/Hrm.Cli` | `aitask` — client dòng lệnh gọi API | Không cần gọi HTTP thủ công |
| `src/Hrm.Indexer` | `hrm-index` — lập chỉ mục mã nguồn vào Qdrant | Dùng embedding |
| `src/Hrm.Application`, `Hrm.Domain`, `Hrm.Infrastructure`, `Hrm.Contracts` | Logic nghiệp vụ, entity, hạ tầng (DB, Git, sandbox…), hợp đồng dữ liệu | Không chạy độc lập |
| `libs/ConnectAI` | Nơi **duy nhất** chứa code gọi AI: HTTP API, AI CLI, embedding, Qdrant | Vendor từ repo `Haff0/ConnectAI` |
| `prompts/` | Prompt có phiên bản (planner, executor, reviewer, repair, triage…) | Đóng gói cùng image |
| `director/` | Quy trình chia plan lớn thành work package cho nhiều AI | Dùng với `dispatch` |
| `evals/`, `tests/Hrm.Evals` | Bộ chấm chất lượng agent/prompt | 21 golden task |
| `deploy/`, `docker/`, `docker-compose.yml` | Triển khai staging/production, Compose | |
| `clients/typescript` | Client TypeScript sinh từ OpenAPI | Cho web/Angular sau này |

Hạ tầng cần có: **PostgreSQL**, **RabbitMQ**; tuỳ tính năng thêm **Qdrant** (tìm code), **Redis**, **Laya** (triage học máy).

---

## 3. Luồng chính: một yêu cầu đi qua hệ thống thế nào

```mermaid
%%{init: {"theme": "base", "themeVariables": {"fontFamily": "Inter, Segoe UI, sans-serif", "background": "transparent", "lineColor": "#94a3b8", "textColor": "#cfdcf7", "primaryTextColor": "#cfdcf7", "edgeLabelBackground": "transparent", "labelBackground": "transparent", "clusterBkg": "transparent", "clusterBorder": "#64748b", "titleColor": "#cbd5e1"}}}%%
flowchart TD
    A([B1: Gửi việc<br/>aitask / HTTP / GitHub / Jira / Rocket.Chat / lịch]) --> B["B2: API kiểm tra quyền, quota<br/>tạo WorkRequest = Queued"]
    B --> C[("B3: DB + Outbox → RabbitMQ")]
    C --> D["B4: Worker nhận việc<br/>Planner lập kế hoạch, chọn tier/model"]
    D --> E{"B5: Cần người duyệt?"}
    E --- Y1([Có]) --> W["AwaitingApproval<br/>chờ approve / reject"]
    W --- Y2([được duyệt]) --> F
    E --- N1([Không]) --> F["B6: Chạy AI CLI trong sandbox<br/>trên bản clone của repo"]
    F --> G["B7: Kiểm tra: guardrail, quét secret,<br/>build/test, tự sửa nếu lỗi"]
    G --> H{"Đạt?"}
    H --- Y3([Có]) --> I["Completed: result.json, patch<br/>tuỳ chọn: đẩy nhánh + mở PR"]
    H --- N2([Không]) --> J["Failed"]
    I --> K["B8: Thông báo: webhook / Slack / Teams<br/>ghi chi phí, transcript, audit"]
    J --> K

    linkStyle 4,5,6,7,12,13 stroke:#4ade80,stroke-width:2px
    linkStyle 8,9,14,15 stroke:#f87171,stroke-width:2px
    classDef client fill:#22d3ee1a,stroke:#22d3ee,stroke-width:2px,color:#22d3ee
    classDef api fill:#2dd4bf1a,stroke:#2dd4bf,stroke-width:2px,color:#2dd4bf
    classDef data fill:#a78bfa1a,stroke:#a78bfa,stroke-width:2px,color:#a78bfa
    classDef worker fill:#fbbf241a,stroke:#fbbf24,stroke-width:2px,color:#fbbf24
    classDef decision fill:#f472b61a,stroke:#f472b6,stroke-width:2px,color:#f472b6
    classDef wait fill:#fb923c1a,stroke:#fb923c,stroke-width:2px,color:#fb923c
    classDef ok fill:#4ade801a,stroke:#4ade80,stroke-width:2px,color:#4ade80
    classDef fail fill:#f871711a,stroke:#f87171,stroke-width:2px,color:#f87171
    classDef notify fill:#60a5fa1a,stroke:#60a5fa,stroke-width:2px,color:#60a5fa
    classDef yes fill:#4ade8040,stroke:#4ade80,stroke-width:2px,color:#5cff94,font-weight:bold
    classDef no fill:#f8717140,stroke:#f87171,stroke-width:2px,color:#ff7d7d,font-weight:bold
    class A client
    class B api
    class C data
    class D,F,G worker
    class E,H decision
    class W wait
    class I ok
    class J fail
    class K notify
    class Y1,Y2,Y3 yes
    class N1,N2 no
```

**Trạng thái của một WorkRequest:** `Queued` → `Running` → `Completed` / `Failed`. Ngoài ra: `AwaitingApproval` (chờ duyệt), `Cancelling` → `Cancelled` (bị huỷ). Chi tiết: [diagram 01](../diagram/01-workrequest-lifecycle.md).

**Hai chế độ làm việc** (`--mode`): `implement` (sửa code) và `analyze` (chỉ phân tích, không sửa).

---

## 4. Danh sách tính năng theo nhóm

Mỗi dòng: *tính năng làm gì* — plan gốc — tài liệu chi tiết. Cột **Mặc định** cho biết cần bật cấu hình hay đã chạy sẵn.

### 4.1. Giao việc và theo dõi (người dùng chạm vào hằng ngày)

| Tính năng | Giải thích dễ hiểu | Mặc định | Plan | Xem thêm |
|---|---|---|---|---|
| **WorkRequest API** | Tạo yêu cầu, xem danh sách, xem chi tiết, xem kết quả. Gửi trùng (cùng `idempotency-key`) không tạo việc mới. | Bật | 001, 006 | `src/Hrm.Api/Hrm.Api.http` |
| **Theo dõi realtime (SSE)** | Xem tiến độ trực tiếp, không phải F5. | Bật | 006 | [diagram 01](../diagram/01-workrequest-lifecycle.md) |
| **Huỷ / chạy lại** | Huỷ việc đang chờ/đang chạy (dừng cả AI CLI); chạy lại việc lỗi hoặc đã huỷ. | Bật | 006 | [code-flow 04](../diagram/code-flow/04-cancel-retry.md) |
| **`aitask` CLI** | `aitask submit "..."`, `status`, `list`, `watch`, `result`, `cancel`, `retry`, `login`. | Bật | 008 | [README CLI](../../src/Hrm.Cli/README.md) |
| **Xem trước (dry-run)** | Hỏi "nếu chạy thì kế hoạch, model, chi phí ước tính là gì?" mà **không chạy thật**. | Bật | 032 | [plan-preview.md](../plan-preview.md) |
| **Dự án (project) & đa tenant** | Mỗi API key thuộc một tenant; dữ liệu tách bằng Row-Level Security. Project có thành viên, quyền, chính sách Git/model riêng. | Bật | 015 | [multi-tenancy.md](../multi-tenancy.md), [diagram 25](../diagram/25-tenant-project.md) |
| **API có phiên bản** | Hợp đồng v1, mô hình lỗi chuẩn, phân trang cursor, OpenAPI, client TypeScript. | Bật | 038 | [api-contract.md](../api-contract.md) |

### 4.2. Chọn AI và chạy AI

| Tính năng | Giải thích dễ hiểu | Mặc định | Plan | Xem thêm |
|---|---|---|---|---|
| **Chạy AI CLI** | Gọi CLI AI như một tiến trình, đọc kết quả theo hợp đồng `result.json`. | Bật | 001 | [code-flow 03](../diagram/code-flow/03-cli-executor-run-attempt.md) |
| **7 adapter CLI** | `claude`, `codex`, `gemini` (có trong image Worker); `aider`, `amazon-q`, `ollama`, `llm` (có adapter, phải tự cài). | Bật | 001, 039 | `src/Hrm.Worker/appsettings.json` → `AiCli` |
| **Chọn model theo độ khó (tier)** | Việc dễ → model rẻ, việc khó → model mạnh. Luật cứng + AI triage nhanh → tier T0–T4. Lỗi thì leo tier. | Bật | 002 | [model-registry.md](../../director/model-registry.md) |
| **ConnectAI — kết nối có tên** | Khai báo một lần trong `AiConnections:<tên>` (HTTP hoặc CLI), mọi nơi dùng lại. Planner **bắt buộc** có connection. | Bật | 041 | [ConnectAI README](../../libs/ConnectAI/README.md) |
| **Prompt có phiên bản** | Prompt nằm trong `prompts/`, ghim được phiên bản; mỗi lần chạy ghi lại dùng prompt nào. | Bật | 024 | [prompt-templates.md](../prompt-templates.md) |
| **Chịu lỗi nhà cung cấp** | Gặp 429/quá tải thì chờ và thử lại có giới hạn, ngắt mạch theo provider, trạng thái `WaitingForProvider`. | Bật (fallback tắt) | 026 | [provider-resilience.md](../provider-resilience.md) |
| **Tìm code & ngữ cảnh** | Lập chỉ mục repo vào Qdrant, tìm code theo nghĩa, đưa đoạn code liên quan vào prompt. | Bật (cần Qdrant) | 010 | [diagram 10](../diagram/10-code-index.md) |
| **Bộ nhớ dự án** | Đọc `AGENTS.md`/`CLAUDE.md`/README của repo + ghi chú dự án đã được duyệt, đưa vào prompt. | Bật | 031 | [project-memory.md](../project-memory.md) |
| **Laya shadow mode** | Mô hình Laya chạy song song LLM triage, chỉ ghi log để học; không ảnh hưởng kết quả. | **Tắt** | (chưa có plan; 045 là bước tiếp) | [laya-shadow-mode.md](../laya-shadow-mode.md) |

### 4.3. An toàn (giữ AI không làm bậy)

| Tính năng | Giải thích dễ hiểu | Mặc định | Plan | Xem thêm |
|---|---|---|---|---|
| **Sandbox** | Mỗi lần chạy AI là một "phòng kín" dùng một lần: chỉ thấy workspace của mình, giới hạn CPU/RAM/thời gian, mạng chỉ tới nhà cung cấp AI. `None` bị từ chối ở production. | Bật (`Auto`) | 012 | [sandbox.md](../sandbox.md) |
| **Cổng phê duyệt** | Việc rủi ro dừng ở `AwaitingApproval`; người khác (không phải người tạo) duyệt/từ chối; quá hạn thì huỷ. | Bật | 021 | [approval-policy.md](../approval-policy.md), [diagram 04](../diagram/04-human-approval-gate.md) |
| **Quét secret** | Che key/token trong prompt, log, kết quả; chặn commit/publish nếu có secret. | Bật | 022 | [output-secret-scanning.md](../output-secret-scanning.md) |
| **Guardrail thay đổi** | So file thật bị sửa với phạm vi cho phép; bảo vệ CI/manifest/scripts; giới hạn kích thước diff; chống prompt injection. | Bật | 023 | [change-guardrails.md](../change-guardrails.md) |
| **API key + scope** | Mọi endpoint cần `X-Api-Key`; lưu hash SHA-256, không lưu key thô. Scope: `work:read/write`, `project:*`, `search:read`, `notification:*`, `metrics:read`, `admin`. | Bật | 004 | [README gốc](../../README.md) |
| **Audit log** | Ghi lại ai làm gì (tạo, duyệt, huỷ, đổi cấu hình…). | Bật | 025 | `AuditController` |

### 4.4. Chất lượng kết quả

| Tính năng | Giải thích dễ hiểu | Mặc định | Plan | Xem thêm |
|---|---|---|---|---|
| **Tự sửa lỗi (self-repair)** | Build/test hỏng → đưa lỗi cho AI sửa lại, có giới hạn số lần/thời gian/tiền; không tiến triển thì dừng. Test không được phép bị xoá để "qua". | Bật | 028 | [self-repair.md](../self-repair.md), [diagram 05](../diagram/05-self-repair-loop.md) |
| **Best-of-N** | Cho 2–3 AI cùng làm một việc, chọn bản tốt nhất (đã qua build/test/review). Chỉ dùng trong `dispatch`. | **Tắt** | 035 | [best-of-n-candidates.md](../best-of-n-candidates.md) |
| **Eval harness** | Chấm điểm agent/prompt trên 21 bài mẫu có đáp án; so sánh model, chi phí; có AI judge. | Chạy tay / CI | 014 | [evals/README.md](../../evals/README.md) |

### 4.5. Đưa code về repo

| Tính năng | Giải thích dễ hiểu | Mặc định | Plan | Xem thêm |
|---|---|---|---|---|
| **Đẩy nhánh & mở PR** | Đẩy kết quả lên nhánh mới và mở Pull Request (draft) với bot credential. | Theo cấu hình project | 011 | [git-pr-integration.md](../git-pr-integration.md) |
| **Xử lý review PR** | Người review comment trên PR do hệ thống mở → AI đọc, phân loại, sửa tiếp; tối đa N vòng, cần duyệt. | **Tắt** | 036 | [pr-review-feedback.md](../pr-review-feedback.md) |
| **Đa repo** | Một thay đổi trải trên nhiều repository, chạy theo thứ tự phụ thuộc, PR liên kết nhau. | **Tắt** | 037 | [multi-repo-requests.md](../multi-repo-requests.md) |

### 4.6. Việc lớn: chia cho nhiều AI (Engineering Director)

| Tính năng | Giải thích dễ hiểu | Mặc định | Plan | Xem thêm |
|---|---|---|---|---|
| **Dispatch** | Lệnh `hrm-worker dispatch` đọc các work package của một plan, dựng sơ đồ phụ thuộc (DAG), **chờ người duyệt** (`--approve`), rồi cho nhiều AI chạy song song, mỗi AI một nhánh. Reviewer chấm, merge tuần tự vào `integration/<plan>`, build/test, ghi báo cáo. Không bao giờ ghi vào `main`. | Chạy tay | 003 | [dispatch.md](../dispatch.md), [director/README.md](../../director/README.md) |

### 4.7. Nguồn yêu cầu tự động (không cần gõ lệnh)

| Tính năng | Giải thích dễ hiểu | Mặc định | Plan | Xem thêm |
|---|---|---|---|---|
| **Từ GitHub Issues / Jira** | Gắn label hoặc comment trên issue → webhook có chữ ký → tạo WorkRequest; hệ thống comment lại trạng thái/PR. | **Tắt** | 029 | [issue-intake.md](../issue-intake.md) |
| **Bảo trì theo lịch** | Lịch cron (ví dụ cập nhật phụ thuộc, dọn nợ kỹ thuật) tự tạo việc; có ngân sách riêng và bắt buộc duyệt. | Không có lịch nào cho tới khi tạo | 033 | [scheduled-maintenance.md](../scheduled-maintenance.md) |
| **Haff trên Rocket.Chat** | Gõ `Hey Haff ...` trong phòng chat → trợ lý trả lời trong thread. Chỉ trả lời văn bản; tác vụ code phải bật riêng sau pilot. | **Tắt** | 040 | [rocket-chat-supporter.md](../rocket-chat-supporter.md) |

### 4.8. Thông báo, chi phí và quan sát

| Tính năng | Giải thích dễ hiểu | Mặc định | Plan | Xem thêm |
|---|---|---|---|---|
| **Thông báo ra ngoài** | Khi việc xong/lỗi/huỷ → gửi webhook HTTP (ký HMAC), Slack hoặc Teams. | Theo subscription | 020 | [notifications.md](../notifications.md) |
| **Chi phí & ngân sách** | Ghi token/USD từng lần chạy; giới hạn theo request/plan/ngày/tháng; vượt thì chặn hoặc xin duyệt ngân sách. Báo cáo chi phí. | Bật | 007 | [cost-and-observability.md](../cost-and-observability.md) |
| **Log, metrics, trace** | Serilog JSON, Prometheus (cần `metrics:read`), OpenTelemetry (OTLP). | Bật | 007 | như trên |
| **Transcript & artifact** | Lưu toàn bộ prompt/output (đã che secret) và file kết quả của mỗi lần chạy để gỡ lỗi; replay offline không gọi AI. | **Tắt** | 030 | [run-diagnostics.md](../run-diagnostics.md) |
| **Trang sức khoẻ hệ thống** | `/ui/health.html` (PostgreSQL, RabbitMQ, Redis, Laya, CLI trên Worker) và `/ui/system.html` (CPU, RAM, mạng, đĩa của API + Worker). `/health/live`, `/health/ready`. | Bật | 049 | [diagram 23](../diagram/23-system-resource-monitoring.md) |

### 4.9. Vận hành (dành cho người triển khai)

| Tính năng | Giải thích dễ hiểu | Plan | Xem thêm |
|---|---|---|---|
| **Hàng đợi tin cậy** | Outbox (không mất việc khi RabbitMQ chập chờn), Inbox (không chạy trùng), DLQ (việc lỗi nằm riêng, xem/phát lại được qua `/api/admin/dlq`), lease (Worker chết thì việc được nhả). | 013 | [messaging-operations.md](../messaging-operations.md) |
| **Migration DB** | Schema do EF Core quản lý; `hrm-migrate` chạy trước API/Worker. | 016 | [README gốc](../../README.md) |
| **Image Worker** | Docker image có sẵn `git`, `claude`, `codex`, `gemini`, chạy non-root. | 017 | [worker-runtime-image.md](../worker-runtime-image.md) |
| **Workspace cache** | Clone nhẹ, cache repo, janitor dọn workspace mồ côi, quota dung lượng. | 034 | [workspace-cache.md](../workspace-cache.md) |
| **Lưu giữ & sao lưu** | Tự xoá dữ liệu cũ theo TTL (có dry-run), backup/restore PostgreSQL, runbook. | 018 | [data-retention.md](../data-retention.md), [backup-restore.md](../backup-restore.md), [runbook](../runbook/README.md) |
| **Phát hành & triển khai** | SemVer, 4 image lên GHCR, staging/production, rollback theo digest. | 027 | [release-deployment.md](../release-deployment.md) |
| **CI & build tái lập** | Build/test tự động; repo tự chứa mọi phụ thuộc (không cần repo anh em). | 005, 019 | `.github/workflows/` |
| **Triển khai local** | Hướng dẫn dựng toàn bộ hệ thống trên một máy. | 044 | [local-deployment](../local-deployment/README.md) |

---

## 5. Trạng thái tính năng: cái gì có thật?

Đây là chỗ dễ rối nhất. Trong repo này, **`done` nghĩa là "code + test tự động đã xong"**, **không** có nghĩa là đã chạy thật với AI thật, GitHub thật, Slack thật trên môi trường thật (quy ước ngày 2026-10-14 trong `documentation/plans/README.md`). Việc chạy thật được gom vào plan 043.

| Mức | Tính năng |
|---|---|
| 🟢 **Có code + test, bật sẵn** | WorkRequest/SSE/huỷ/chạy lại, `aitask`, routing tier, sandbox, approval, quét secret, guardrail, tự sửa lỗi, chi phí/ngân sách, audit, prompt có phiên bản, chịu lỗi provider, bộ nhớ dự án, dry-run, đa tenant, hàng đợi tin cậy, migration, retention, health/system UI |
| 🟡 **Có code + test, phải tự bật** | Best-of-N (035), xử lý review PR (036), đa repo (037), issue intake (029), transcript (030), Haff/Rocket.Chat (040), Laya shadow, thông báo (cần tạo subscription), lịch bảo trì (cần tạo lịch) |
| 🟠 **Đang làm dở** (`in-progress`) | 010 tìm code (thiếu test đầy đủ), 011 Git/PR (chưa lưu PR vào DB, chưa webhook/polling), 041 ConnectAI (thiếu test tự động + nghiệm thu) |
| ⚪ **Chỉ là kế hoạch** (`draft`/`approved`, chưa có code) | 009 web dashboard (chưa có thư mục `web/`), 042 Planner chọn model theo độ khó, 043 nghiệm thu thực tế tổng hợp, 044 triển khai local (có tài liệu, chưa chạy), 045 Laya làm triage chính, 046 nhập case eval ngoài, 047/048 theo dõi lệnh shell của AI qua WezTerm, 050 chốt hướng giao diện web |
| ⚠️ **Chưa ai chạy thật** | Gần như mọi tính năng: chưa nghiệm thu với provider AI thật, GitHub/Jira/Slack/Teams/Rocket.Chat thật, nhiều Worker, crash/restart. Xem phần "còn:" trong từng plan. |

> **Không có giao diện web quản lý.** Hiện chỉ có 2 trang tĩnh xem sức khoẻ/tài nguyên. Muốn tạo/xem/duyệt việc thì dùng `aitask` hoặc gọi API (`src/Hrm.Api/Hrm.Api.http`).

---

## 6. Tra nhanh: "Tôi muốn… thì dùng gì?"

| Tôi muốn… | Dùng |
|---|---|
| Nhờ AI sửa một lỗi trong repo | `aitask submit "..." --repo <url> --branch <b> --mode implement --wait` |
| Chỉ hỏi AI phân tích, không sửa | `aitask submit "..." --mode analyze` |
| Biết trước sẽ tốn bao nhiêu, dùng model nào | `POST /api/work-requests/preview` (plan 032) |
| Xem việc đang chạy tới đâu | `aitask watch <id>` |
| Huỷ / chạy lại | `aitask cancel <id>` / `aitask retry <id>` |
| Lấy kết quả | `aitask result <id> --out result.json` |
| Duyệt việc đang chờ | `POST /api/work-requests/{id}/approve` hoặc `/reject` |
| Giao một plan lớn cho nhiều AI | `hrm-worker dispatch --plan <id> --packages director/work-packages/<id>` (xem DAG) rồi thêm `--approve` |
| Tạo việc từ issue GitHub/Jira | Bật issue intake (plan 029) |
| Nhận thông báo khi xong | `POST /api/notification-subscriptions` |
| Xem chi phí | `GET /api/reports/cost`; quyết định routing: `GET /api/routing/report` |
| Xem hệ thống có khoẻ không | `/ui/health.html`, `/ui/system.html`, `/health/ready` |
| Gỡ lỗi một lần chạy AI | Bật Run diagnostics (030), xem transcript/artifact |
| Tìm code theo ý nghĩa | `hrm-index` rồi `POST /api/code-search/query` |
| Việc lỗi bị kẹt trong DLQ | `/api/admin/dlq` (scope `admin`) |

---

## 7. Những từ hay gây nhầm

| Từ | Nghĩa trong hệ thống | Không nhầm với |
|---|---|---|
| **WorkRequest** | Một yêu cầu công việc (cái bạn gửi). | — |
| **AgentRun / run** | Một lần chạy AI cho WorkRequest. Một request có thể có nhiều run (retry, repair). | WorkRequest |
| **Work package** | Một mảnh việc nhỏ do Director cắt ra từ plan lớn, dùng trong `dispatch`. | WorkRequest |
| **Plan** (`documentation/plans/NNN`) | Tài liệu kế hoạch **phát triển chính hệ thống này** (50 file). | Planner |
| **Planner** | Bước trong Worker: AI lập kế hoạch cho *một* WorkRequest. | Plan trong `documentation/plans` |
| **Manager / Executor** | Bước trong Worker: chạy AI CLI thực hiện kế hoạch. | Planner |
| **Engineering Director** | Vai trò chia plan lớn thành work package, điều phối nhiều AI (`director/`, `dispatch`). | Planner |
| **Tier T0–T4** | Mức độ khó → model tương ứng (T0 triage, T1 dễ … T4 kiến trúc). | — |
| **Triage** | Đánh giá nhanh độ khó để chọn tier. | Review |
| **Tenant / Project** | Tenant = tổ chức (tách dữ liệu tuyệt đối). Project = dự án bên trong tenant (thành viên, chính sách). | — |
| **Laya** | Mô hình học máy dự đoán độ khó, đang ở chế độ "shadow" (chỉ ghi log). | Haff |
| **Haff** | Trợ lý chat trên Rocket.Chat, gọi bằng `Hey Haff`. | Laya |
| **ConnectAI** | Thư viện gom mọi kết nối AI (HTTP, CLI, embedding, Qdrant). | — |
| **Sandbox** | Môi trường cách ly khi chạy AI CLI. | Worktree |
| **`done`** | Code + test tự động xong. **Chưa** chắc đã chạy thật. | "Đã lên production" |

---

## 8. Không phải tính năng sản phẩm (dễ lẫn vào)

Repo này chứa thêm các thứ **phục vụ người/AI phát triển repo**, không phải tính năng của hệ thống HRM:

- `ai/`, `AGENTS.md`, `CLAUDE.md`, `GEMINI.md`, `.claude/skills/`, `.agents/skills/` — quy tắc và skill cho AI agent khi sửa repo (worktree, CSharpier, đọc thành tiếng…).
- `documentation/plan-tasks/`, `documentation/jira-tasks/`, `documentation/lessons/` — log làm việc và bài học của agent.
- `worktree/` — các checkout tạm theo task, không commit.
- Plan 047/048 (WezTerm) — theo dõi lệnh shell mà AI chạy trên máy dev, không phải tính năng của API/Worker.
- `scaffold-hrmai.ps1`, `qdrant-index-preview.txt` — tiện ích/đầu ra cục bộ.

---

## 9. Đọc gì tiếp theo

1. [diagram/00-obsidian-overview.md](../diagram/00-obsidian-overview.md) — sơ đồ tổng quan, mở bằng Obsidian.
2. [diagram/01-workrequest-lifecycle.md](../diagram/01-workrequest-lifecycle.md) — luồng lõi chi tiết.
3. [local-deployment/04-feature-matrix.md](../local-deployment/04-feature-matrix.md) — điều kiện để chạy từng tính năng.
4. [plans/README.md](../plans/README.md) — trạng thái chính thức của 50 plan.
5. [diagram/code-flow/13-api-endpoint-map.md](../diagram/code-flow/13-api-endpoint-map.md) — bản đồ endpoint API.
