# documentation/plans/ — Kế hoạch triển khai theo tính năng

Mỗi tính năng có **một file plan** `NNN-ten-tinh-nang.md`. Plan là nguồn sự thật cho *làm gì, theo thứ tự nào, xong khi nào*.
Plan **không** giao việc cho AI; việc đó thuộc luồng điều phối (skill `agent-orchestrator`, `ai-project/work-split.md`).

## Quy ước
- Đánh số tăng dần, không tái sử dụng số. Tên kebab-case.
- Dựa trên [`_template.md`](_template.md). Phải có đủ: Mục tiêu, Phạm vi, Phase, Tiêu chí hoàn thành, Rủi ro.
- Mỗi phase phải **kiểm chứng được** (lệnh build/test hoặc hành vi quan sát được).
- Trạng thái ở đầu file: `draft | approved | in-progress | done | abandoned`.
- Đổi phạm vi sau khi `approved` → ghi vào mục "Nhật ký thay đổi", không sửa lặng lẽ.
- Skill viết plan: `.agents/skills/plan-author`.
- Diagram (`documentation/diagram/` workflow, `documentation/diagram/code-flow/` đường đi qua hàm) không bắt buộc ngay khi viết plan: viết plan xong thì hỏi người dùng có vẽ không; có thể vẽ sau. Plan có diagram thì liệt kê ở mục "Diagram" của plan, code bám theo diagram; lệch thì sửa diagram và ghi "Nhật ký thay đổi" trước khi sửa code.

## Nhấn mạnh trong plan

Văn bản cần nổi bật trong plan theo cùng phương pháp nhãn tích hợp và tín hiệu như diagram (xem [mục 10 của chuẩn Mermaid](../diagram/README-mermaid-style.md#10-nhãn-tích-hợp-và-tín-hiệu-integrated-labels--signaling), nguồn Recipe 6 của playbook): đặt **sát điều nó nói về**, **mang chữ nhãn** (không dựa riêng vào màu, icon hay in đậm), và **chỉ dùng cho điều người đọc không được bỏ sót**.

| Cần nổi bật | Callout (Obsidian) | Dùng khi |
|-------------|--------------------|----------|
| Quyết định đã chốt | `> [!important] Quyết định` | Không hỏi lại, ví dụ lựa chọn công nghệ theo yêu cầu chủ dự án |
| Chưa kiểm chứng | `> [!warning] Chưa kiểm chứng` | Plan `done` hoặc phase xong nhưng thiếu bằng chứng chạy thật |
| Cảnh báo an toàn | `> [!warning] Cảnh báo` | Xoá dữ liệu, migration không đảo ngược, bảo mật, thao tác ngoài hệ thống |
| Câu hỏi mở cần người quyết | `> [!question] Câu hỏi mở` | Chưa thể chốt bằng code hay tài liệu |

Quy tắc:
1. **Chữ nhãn ở dòng đầu callout** (`Quyết định`, `Chưa kiểm chứng`...). Viewer không vẽ callout (ví dụ GitHub hiện blockquote thường) vẫn đọc ra loại thông tin.
2. **Một callout, một ý**, đặt ngay dưới mục, phase hoặc tiêu chí mà nó nói đến; không gom hết xuống cuối trang.
3. **Dùng hiếm.** Mọi thứ đều nổi thì không gì nổi. Nội dung thường không bọc callout.
4. Trong callout `Chưa kiểm chứng`, mỗi gạch đầu dòng nêu rõ cái gì chưa chạy, ở đâu và thiếu gì. Dùng các nhãn đầu dòng **Đã kiểm:**, **Chưa kiểm:**, **Suy luận:** để tách điều đã chạy, điều chưa chạy và điều suy ra.
5. In đậm chỉ cho từ khoá người đọc quét (nhãn trường, trạng thái, "chưa chạy"), không in đậm cả câu.
6. Dòng `Trạng thái`: từ khoá trạng thái (`draft`, `approved`, `in-progress`, `done`, `abandoned`) đứng đầu, chi tiết sau dấu `—`. Mức rủi ro dùng đúng từ Cao, Trung bình, Thấp.

Áp dụng khi tạo hoặc sửa plan; plan cũ bổ sung khi chạm tới, không sửa hàng loạt. Ví dụ: plan [009](009-web-dashboard.md), mục 5 và mục 6.

## Mục lục
| # | Plan | Trạng thái | Phụ thuộc |
|---|------|-----------|-----------|
| 001 | [AI CLI Runner](001-ai-cli-runner.md) | done | — |
| 002 | [Complexity Router (chọn model theo độ phức tạp)](002-complexity-router.md) | done | 001 (còn: chi phí triage < 5% → chuyển sang plan 007; timeout triage với CLI thật chưa kiểm chứng) |
| 003 | [Multi-agent Dispatch (Director điều phối nhiều AI CLI)](003-multi-agent-dispatch.md) | done | 001, 002 (còn: chạy plan thật với CLI AI thật + Docker chưa kiểm chứng) |
| 004 | [Bảo mật API & quản lý secret](004-api-security-hardening.md) | done | 001 |
| 005 | [CI & tự động hoá kiểm thử](005-ci-and-test-automation.md) | done | — (còn: bật branch protection cần admin; scope guard chưa chạy trên PR `ai/*` thật) |
| 006 | [API vòng đời WorkRequest (list, huỷ, SSE)](006-work-request-lifecycle-api.md) | done | 001 |
| 007 | [Theo dõi chi phí, ngân sách & observability](007-cost-tracking-and-budget.md) | done — budget/usage/report, dispatch/triage và exporters có test; còn collector/provider và đo triage thật | 001, 002 |
| 008 | [Công cụ dòng lệnh aitask (client)](008-aitask-client-cli.md) | done | 001, 006 (còn: lấy patch qua API → plan 011; CI 3 OS chưa chạy thật trên GitHub) |
| 009 | [Web dashboard theo dõi & điều phối](009-web-dashboard.md) | done — code + test tự động Phase 1–4 xong; nghiệm thu với API/Worker/DB/nginx thật và CI GitHub để sau, DoD chưa tick | 004, 006, 007 |
| 010 | [Lập chỉ mục mã nguồn & ngữ cảnh cho prompt](010-code-index-and-context.md) | in-progress — code index/context đã merge; còn test tự động index đầy đủ/tăng dần và context | 001, 002 |
| 011 | [Tích hợp Git: đẩy nhánh & mở Pull Request](011-git-pr-integration.md) | in-progress — còn lưu PR vào DB, webhook/polling, provider khác và tích hợp quy trình | 001, 003 |
| 012 | [Cô lập thực thi AI CLI (sandbox)](012-cli-sandbox-isolation.md) | done — đóng phần triển khai theo quyết định người dùng; còn kiểm thử chạy thật và giới hạn backend đã công bố | 001 |
| 013 | [Độ tin cậy hàng đợi & mở rộng Worker](013-messaging-reliability.md) | done — đóng phần triển khai theo quyết định người dùng; còn process crash/SIGTERM và Compose scale E2E | 001 |
| 014 | [Bộ đánh giá chất lượng agent & prompt (eval)](014-agent-evaluation-harness.md) | done — 21 golden tasks, live runner/judge/budget/history/CI có test; còn nghiệm thu provider/judge–người/GitHub thật | 001, 002, 007 |
| 015 | [Dự án & đa người dùng/đa tenant](015-projects-and-multi-tenancy.md) | done — hoàn tất code/test tự động, nghiệm thu thực tế để sau | 004, 006 (còn: nghiệm thu API/Worker/RabbitMQ, AI/sandbox và PR với provider thật trên môi trường triển khai) |
| 016 | [Quản lý schema DB: EF migrations](016-database-migrations.md) | done | 001 (CI run 38382189589: migration/Compose smoke trên Postgres thật, API/Worker khởi động, idempotence xanh) |
| 017 | [Image Worker có AI CLI & môi trường chạy thực](017-worker-runtime-image.md) | done | 001, 005 (Docker + Compose workspace TTL CI [38384520415](https://github.com/Haff0/AI-Tool-Management/actions/runs/38384520415); còn: CLI login/headless với credential thật chưa kiểm chứng) |
| 018 | [Vòng đời dữ liệu, sao lưu & vận hành (runbook)](018-data-retention-and-operations.md) | done — CI [38387404214](https://github.com/Haff0/AI-Tool-Management/actions/runs/38387404214): backup/restore drill PostgreSQL, build và integration xanh | 013, 016 |
| 019 | [Phụ thuộc ngoài repo & build tái lập được](019-external-dependencies-reproducible-build.md) | done — CI [38387404214](https://github.com/Haff0/AI-Tool-Management/actions/runs/38387404214): Docker/Compose build và startup xanh | — |
| 020 | [Thông báo & webhook gửi ra ngoài (Slack/Teams/HTTP)](020-outbound-notifications-webhooks.md) | done | 004, 006, 013 (còn: chưa gửi tới Slack/Teams thật; test Postgres thật chạy ở CI) |
| 021 | [Cổng phê duyệt của con người (duyệt kế hoạch/diff)](021-human-approval-gate.md) | done — RLS/API/audit/CLI và test PostgreSQL đạt; còn Worker/RabbitMQ/CLI E2E thật | 001, 003, 006 |
| 022 | [Quét bí mật & kiểm soát rò rỉ trong đầu ra AI](022-output-secret-scanning.md) | done — code/test tự động hoàn tất, đã push main | 001, 004, 011 (còn: nghiệm thu CLI/sandbox/provider và API/Worker thật) |
| 023 | [Guardrail thay đổi của agent (scope file, đường dẫn bảo vệ, chống prompt injection)](023-agent-guardrails-change-policy.md) | done — triển khai trước, tạo test sau; guardrail/approval/report/injection có test | 001, 003, 011, 021 (còn: migration PostgreSQL và nghiệm thu CLI/Worker/provider thật) |
| 024 | [Quản lý prompt & hồ sơ agent có phiên bản](024-prompt-template-management.md) | done — template/profile/version/API/eval hoàn tất, triển khai trước rồi tạo test | 001, 002, 014 (còn: áp migration PostgreSQL, nghiệm thu provider/Worker thật và quality evidence) |
| 025 | [Nhật ký kiểm toán (audit log) hành động hệ thống](025-audit-log.md) | done — code audit đã merge, test Audit đạt; còn nghiệm thu vận hành trên dịch vụ thật | 004, 006, 015 |
| 026 | [Chịu lỗi nhà cung cấp AI: rate limit, quota & chuyển dự phòng](026-ai-provider-resilience-rate-limits.md) | done — classifier/gate/retry/fallback/cost/API/SSE hoàn tất, triển khai trước rồi tạo test | 001, 002, 007, 013 (còn: áp migration PostgreSQL, nghiệm thu provider/Worker thật và quality evidence) |
| 027 | [Phát hành & triển khai (versioning, registry, môi trường)](027-release-and-deployment.md) | done — version/4 image/release/deploy/rollback và test tự động hoàn tất; chưa phát hành/triển khai thật | 005, 016, 017, 018 |
| 028 | [Vòng lặp tự sửa lỗi build/test (self-repair)](028-self-repair-loop.md) | done — vòng repair/sandbox/history/API/SSE/budget/dispatch và test tự động hoàn tất; còn nghiệm thu thật/evidence provider | 001, 003, 007, 023, 026 |
| 029 | [Nạp yêu cầu từ issue tracker (GitHub Issues/Jira → WorkRequest)](029-issue-tracker-intake.md) | done | 004, 006, 011, 015, 020 |
| 030 | [Lưu vết chạy (transcript) & artifact để gỡ lỗi/replay](030-run-transcript-and-artifacts.md) | done | 001, 006, 018, 022 |
| 031 | [Quy ước repo & bộ nhớ dự án cho agent](031-repo-conventions-memory.md) | done | 010, 015, 024 |
| 032 | [Chạy thử (dry-run): xem trước kế hoạch, model và chi phí](032-dry-run-plan-preview.md) | done | 002, 003, 006, 007, 021 |
| 033 | [Tác vụ định kỳ & bảo trì tự động (cập nhật phụ thuộc, dọn nợ kỹ thuật)](033-scheduled-maintenance-tasks.md) | done | 007, 011, 015, 021, 023, 028 |
| 034 | [Workspace: bộ nhớ đệm repo, clone nhẹ & dọn dẹp vòng đời](034-workspace-cache-and-lifecycle.md) | done | 001, 012, 013, 017, 018 |
| 035 | [Nhiều ứng viên song song (best-of-N) và chọn kết quả tốt nhất](035-best-of-n-candidates.md) | done — code/44 test mới hoàn tất; còn nghiệm thu thật | 002, 003, 007, 014, 026, 028, 034 |
| 036 | [Vòng phản hồi review PR: agent xử lý bình luận của người duyệt](036-pr-review-feedback-loop.md) | done — code/56 test mới hoàn tất; còn nghiệm thu thật | 003, 011, 021, 023, 028, 029 |
| 037 | [Yêu cầu đa repo (một thay đổi trải trên nhiều repository)](037-multi-repo-requests.md) | done — code + 89 test mới; full regression queued, nghiệm thu thật để sau | 003, 011, 015, 021, 034 |
| 038 | [Hợp đồng API, mô hình lỗi chuẩn & phiên bản hoá](038-api-contract-and-versioning.md) | done — 70 test mới đạt; full regression/live/Angular009 để queue | 004, 006, 008, 009 |
| 039 | [Adapter bổ sung cho các AI CLI còn thiếu (Aider, Amazon Q, Ollama, LLM)](039-additional-ai-cli-adapters.md) | done | 001 (còn: chưa chạy với Aider/Amazon Q/Ollama/LLM thật; image Worker chưa cài 4 CLI → plan 017) |
| 040 | [Haff: supporter Rocket.Chat qua API, gọi bằng Hey Haff](040-rocket-chat-haff-supporter.md) | done — 87 test mới đạt; test thực tế/full regression để queue, feature tắt mặc định | 004, 007, 013, 015, 016, 022, 024, 025, 026; 006/021/023 khi bật tác vụ code |
| 041 | [Hợp nhất mọi kết nối AI vào thư viện ConnectAI (HTTP API, AI CLI, embedding/Qdrant)](041-connectai-unified-ai-connectivity.md) | in-progress — code Phase 0–7 xong; còn test tự động và nghiệm thu thật | 001, 002, 007, 010, 012, 019, 026, 039 |
| 042 | [Planner chọn model theo độ phức tạp (bản tạm)](042-planner-complexity-routing.md) | draft | 002, 007, 041 |
| 043 | [Nghiệm thu thực tế tổng hợp (live acceptance)](043-live-acceptance-verification.md) | draft | 005, 013, 014, 015, 018, 027, 033, 034, 035, 036, 040, 041 |
| 044 | [Triển khai trên máy toàn bộ tính năng hiện có](044-local-deployment-all-features.md) | draft — có bộ hướng dẫn local, workflow 22 và code-flow 17; chưa triển khai | 004, 007, 012, 013, 015–019, 024, 027, 040, 041; liên quan 043 |
| 045 | [Laya làm triage chính (từ shadow mode sang primary)](045-laya-primary-triage.md) | draft | 002, 007, 014 (liên quan: `documentation/laya-shadow-mode.md`) |
| 046 | [Nhập case đánh giá từ bộ benchmark bên ngoài](046-external-eval-case-import.md) | draft | 014, 007 (liên quan: 043, 045) |
| 047 | [Kiểm soát và theo dõi lệnh shell của AI qua phiên WezTerm](047-wezterm-ai-shell-control.md) | done (chưa nghiệm thu thực tế) | 012, 022, 023, 030 (liên quan: `ai/hooks`, `~/.wezterm.lua`) |
| 048 | [Bổ sung danh sách mẫu cảnh báo shell (chờ)](048-shell-policy-pattern-catalog.md) | draft | 047 |
| 049 | [Theo dõi tài nguyên máy và sức khoẻ hệ thống (API + Worker)](049-system-resource-monitoring.md) | done — `/health/system` cần `metrics:read`, 41 test Observability, đọc cgroup v2; còn nghiệm thu Compose/trình duyệt | 007, 013, 044 |
| 050 | [Chốt hướng giao diện web: trang tĩnh `wwwroot/ui` hay Angular của 009](050-web-ui-direction.md) | draft | 009, 038, 049 |
| 051 | [Haff trên Rocket.Chat gọi AI qua HTTP hoặc CLI theo cấu hình](051-rocket-chat-ai-backend-http-or-cli.md) | in-progress — code Phase 0–4; feature 242 pass/5 skip, Release/contract đạt; full regression còn lỗi baseline/không ổn định; Phase 5 pending | 040, 041, 012, 026, 007, 039; liên quan 017, 043 |
| 052 | [YT-2597: sửa Gift Aid sai trên booking](052-yt-2597-gift-aid-fix.md) | in-progress — BE-02/03/05 Verified locally; còn UAT/Data nghiệm thu | — |
| 053 | [DEP-308: backend cherry-pick 17 ticket](053-dep-308-backend-cherry-pick.md) | in-progress — dừng ở YS-12311 chờ quyết định | — |
| 054 | [Dọn database customer AWC trên UAT](054-awc-uat-customer-database-cleanup.md) | draft | repo AWC; inventory từ Data |
| 079 | [Cải thiện deploy UAT cho tag all-mem-uat, all-ticketing-uat và all-mobile-uat](not-done/079-bitbucket-deploy-pipeline-improvement/079-bitbucket-deploy-pipeline-improvement.md) | in-progress — đã sửa script và yml ở local (chưa commit, chưa chạy trên server); chờ người dùng triển khai và thử UAT | — (liên quan: repo Membership, Ticketing, Stock) |
| 081 | [Dashboard theo dõi AI Orchestrator (sơ đồ node, log song song, PowerShell thật)](not-done/081-orchestrator-runs-dashboard/081-orchestrator-runs-dashboard.md) | draft — đã chốt hướng giao diện, chưa có code | 067, 080 (liên quan: 047) |

## Quy ước đóng plan theo quyết định người dùng (2026-10-14)

Plan có phần triển khai hoàn tất và chỉ còn kiểm thử chạy thật/thủ công được ghi `done`, kèm danh sách kiểm chứng còn thiếu trong file plan. Không tick checkbox kiểm thử chưa chạy, không coi `done` là bằng chứng đã nghiệm thu production. Plan còn thiếu code, test tự động theo phạm vi hoặc test tự động đang đỏ vẫn giữ `in-progress`.

Rà soát tại `main` commit `ae00272`: đóng 012, 013, 025; giữ mở 007, 010, 011, 014, 015, 021. Tổng tại lần rà soát: 16 done, 6 in-progress, 16 approved, 1 draft. Test lọc liên quan: 541 đạt, 59 bỏ qua, 2 lỗi Tenancy (endpoint approval chưa kê trong coverage; ApprovalRequests thiếu trong RLS). Đã sửa import ở ApprovalsController để API build được.

## Ghi chú lịch sử WIP (2026-10-13)

Các ghi chú “chưa merge” cho 007/010/018/025 đã lỗi thời: code và migration đã có trên main. Plan 018 đã đóng với bằng chứng CI trong file plan; 025 được đóng theo quy ước ở trên. 007 và 010 giữ mở vì các phần triển khai/test tự động còn thiếu. Trạng thái CI mới nhất chưa được xác minh trong lần rà soát 2026-10-14 vì GitHub API trả Forbidden; các liên kết CI trong plan là bằng chứng được ghi trước đó.

## Hoàn tất plan 021 (2026-10-14)

Plan 021 đã hoàn tất code và kiểm thử tự động: RLS cho ApprovalRequests, API/cô lập tenant/quyền duyệt, atomic audit, snapshot không cắt bớt, tắt gate dev và hợp đồng CLI AwaitingApproval. Release build đạt; 1.495 test không Integration đạt (65 bỏ qua), 6 test PostgreSQL thật đạt; model không lệch migration. Các lỗi Tenancy ghi ở lần rà soát trên đã được sửa. Còn kiểm Worker process restart + RabbitMQ/CLI thật theo danh sách trong plan.

Tổng hiện tại: **17 done, 5 in-progress, 16 approved, 1 draft**. Các plan còn in-progress: **007, 010, 011, 014, 015**. Theo yêu cầu người dùng: hoàn tất mỗi plan thì commit/push trực tiếp main, báo kết quả và hỏi trước khi làm plan tiếp theo.

## Hoàn tất plan 007 (2026-10-14)

Đã có Serilog JSON, Prometheus có quyền metrics:read, OTLP, trace qua Outbox/RabbitMQ/CLI, dispatch/triage ledger, report USD và test compensation/concurrency/project isolation. Release build đạt; 1.518 test không Integration đạt (65 bỏ qua), 5 test PostgreSQL thật đạt; không lệch model/migration. Chưa đo triage <5% trên run thật và chưa kiểm collector/provider thật: giữ rõ trong plan, không tick tiêu chí đó.

Tổng hiện tại: **18 done, 4 in-progress, 16 approved, 1 draft**. Các plan còn in-progress: **010, 011, 014, 015**. Chờ người dùng chọn/đồng ý trước khi thực hiện plan tiếp theo.


## Hoàn tất phần triển khai plan 014 (2026-10-14)

Đã hoàn tất 6 phase và commit/push sau từng phase: schema/runner, independent grading, 21 golden code tasks, production CLI/validator + usage/budget/history, independent HTTP judge/calibration/router evidence và CI gate/provider workflow. Release build và format đạt; 1.553 test thường đạt (65 skip), 8 test PostgreSQL thật và 8 test verifier đạt; golden baseline 21/21 đạt, reference/empty controls 42 lượt đúng kỳ vọng. Đóng done theo quy ước đã thống nhất, giữ rõ nghiệm thu model thật/judge–người/GitHub chưa chạy trong plan. Không có synthetic result được dùng để chỉnh luật tier.

Thông tin người dùng xác nhận plan 010 đã xong ở phiên khác được giữ làm bối cảnh chọn plan; mục 010 trong checkout lần này chưa có cập nhật đó. Không thay đổi code/trạng thái 010 trong phần việc 014. Chờ người dùng chọn trước khi làm plan tiếp theo.

## Hoàn tất phần triển khai plan 015 (2026-10-14)

Đã nối các chính sách Git/review theo project vào WorkRequest API/Worker, bổ sung resume từ immutable diff snapshot và publish draft PR có metadata. Test thường 1.578 đạt, 65 skip; Release build và whitespace đạt. Hai test Tenancy PostgreSQL (migration dữ liệu cũ/RLS role hạn chế) đã đạt trong lần rà soát trước; không chạy lại nghiệm thu thực tế trong lượt này. Đóng done theo yêu cầu người dùng, giữ checklist nghiệm thu chưa chạy trong plan. Người dùng cũng xác nhận 011 đã xong nhưng chưa test thực tế; phần việc này chỉ cập nhật trạng thái 015.

## Hoàn tất phần triển khai plan 022 (2026-10-14)

Scanner regex/entropy/allowlist/custom rules, redaction runner/prompt/log/JSON, scan Git thật/commit trung gian, Block/RequireApproval/Warn, guard commit/publish và lọc indexing/context đã có test. Test thường 1.627 đạt, 65 skip; Release build với `-warnaserror` đạt. Nghiệm thu CLI/provider/vận hành thật để sau. Đã commit từng phần và push thành công lên main; lỗi xác thực lúc fetch ban đầu không còn chặn xuất bản. Không tự bắt đầu plan khác.

## Hoàn tất phần triển khai plan 023 (2026-10-15)

Đã hoàn tất policy/evaluator/project limits, Git inspector/rollback, WorkRequest approval/resume, dispatch/commit gate, báo cáo API/ledger và khung prompt chống injection; commit từng phần. Theo yêu cầu người dùng, chỉ bắt đầu tạo test case sau khi toàn bộ triển khai/tài liệu đã xong. Bổ sung 38 test, tổng 1.665 đạt và 65 skip; build `-warnaserror`, whitespace và model/migration offline đạt. Hai fixture injection có 4 lượt reference/empty control đúng kỳ vọng; chưa nghiệm thu model thật. Đóng done, giữ checklist PostgreSQL/CLI/Worker/GitHub thật trong plan; chưa bắt đầu plan khác.


## Hoàn tất phần triển khai plan 027 (2026-10-15)

Đã hoàn tất code toàn bộ phase và commit trước khi tạo test case. Có SemVer/assembly/API version,
changelog, release GHCR 4 image qua CI/Trivy, Compose staging/production tách biệt, backup/migrate/smoke,
rollback theo compatibility và journal crash. Build Release 0 warning/error; 1.801 test .NET đạt
(47 skip), 33 test deployment/release và 12 test evidence gate đạt; actionlint/format/model check đạt.
Publish API/Worker và endpoint từ artifact với version/revision override đã kiểm tra. Còn phát hành
image, PowerShell, deploy/rollback/restore trên VM thật và evidence provider (lần release đầu sẽ chặn
khi thiếu); các mục này giữ chưa tick trong plan. Plan tiếp theo: **028 — vòng lặp tự sửa lỗi build/test**.


## Hoàn tất phần triển khai plan 028 (2026-10-15)

Hoàn tất toàn bộ code trước checkpoint `0446a59`, sau đó mới thêm 60 test case. Có validation build/test
độc lập trong sandbox, vòng repair cùng workspace với giới hạn attempt/time/token/USD/run, dừng khi không
tiến triển/lỗi hạ tầng, freeze test/config và so total/executed count, template repair có phiên bản,
RepairAttempts theo tenant/RLS/retention, result/SSE, cost riêng từng invocation và tích hợp Worker/dispatch.
Release build 0 warning/error; **1.861 test .NET đạt (47 skip), 45 test Python đạt**, format/model check và
API/Worker publish với 7 template đạt. Migration `20261015073028_AddRepairAttempts` mới sinh, chưa áp DB thật.
Còn Worker/CLI/sandbox/DB thật và provider evidence; gate tương ứng vẫn FAIL do thiếu current.json, không
hạ gate hay coi là đã nghiệm thu. Plan kế tiếp: **029 — nạp yêu cầu từ issue tracker**; chờ người dùng đồng ý.


## Hoàn tất phần triển khai plan 029 (2026-10-15)

Đã hoàn tất production code/docs ở `742253f`, sau đó mới thêm 63 test. GitHub/Jira Cloud intake có
HMAC raw body, binding tenant/project/actor, kiểm quyền GitHub hiện tại, encrypted durable inbox,
ExternalRef và hash receipt chống replay sau retention, quota/project defaults, atomic report outbox,
FIFO/lease/retry, marker dedupe comment và managed labels; ExternalRef hiển thị API/CLI.
Release build 0 warning/error; **1.924 test .NET đạt (47 skip), 45 test Python đạt**; format, EF model,
SQL idempotent offline và publish API/Worker với 7 template đạt. Migration `20261015091251_AddIssueIntake`
chưa áp DB thật. Bot quyền tối thiểu, webhook/comment/PR, gateway Jira, PostgreSQL/RLS/concurrency và
provider evidence thực tế để sau, checklist vẫn chưa tick. Plan 029 không thay nguồn yêu cầu evidence gate;
nghiệm thu provider/release các plan trước vẫn hoãn. Plan kế tiếp: **030 — lưu vết chạy & artifact**; chờ người dùng đồng ý.


## Hoàn tất phần triển khai plan 030 (2026-10-17)

Production code/docs hoàn tất ở `a636a27` trước khi tạo test cases. Feature opt-in có structured JSONL
và artifact file/volume riêng, RunArtifacts tenant/RLS index, prompt/output redaction (cả JSONL),
background bounded capture, API project/run auth/paging/SSE/resume/download, retention theo 018,
cleanup sau hard delete và offline replay. Docker/Compose có volume API read-only, Worker ghi ngoài sandbox.
Thêm 49 .NET case và 15 Python replay case; tổng **1.973 .NET pass/47 skip, 60 Python pass**.
Release build 0 warning/error, format/actionlint/model/SQL generation/Compose config và publish 7 template
mỗi Api/Worker đạt. Migration `20261016173027_AddRunArtifacts` chưa áp DB thật; Docker volume, CLI/provider,
crash/load/RLS/backup/restore thực tế hoãn và chưa tick. Không đổi/hạ provider evidence gate.
Plan tiếp theo: **031 — quy ước repo và bộ nhớ dự án cho agent**; chờ người dùng đồng ý.


## Hoàn tất phần triển khai plan 033 (2026-10-18)

Hoàn tất cron/múi giờ, lịch sử tenant/RLS, Worker transaction/advisory lock + idempotency,
chống chạy chồng/PR mở, ngân sách snapshot/counters không bypass, cổng duyệt plan/diff bắt buộc,
CRUD/role/revision/run-now và hai mẫu bảo trì. Production checkpoint `f0ac5b0` trước mọi test case;
commit sau từng phase. Thêm 49 .NET case; toàn bộ **2.107 pass/47 skip/0 fail**, **62 Python pass**;
build/format/EF offline/publish API/Worker đạt. Migration PostgreSQL và nghiệm thu Worker/provider/PR
thật để sau, checklist chưa tick. Plan tiếp theo **034 — workspace cache và lifecycle**; chờ người dùng đồng ý.


## Hoàn tất phần triển khai plan 034 (2026-10-19)

Production code/docs hoàn tất trước checkpoint `ccd4395`, sau đó mới tạo34test case. Có Partial/Shallow/Full,
checkout ngoài repo lock, usage lease/owner cho worktree phụ, janitor xuyên tenant và trạng thái/reaper,
quota admission/LRU/GC/metrics, submodule/LFS policy và an toàn link/namespace/cleanup handle cũ.
Build Release0warning/error; **2.141 .NET pass/47 skip/0 fail** với lệnh mặc định sau cấu hình collection tuần tự,
**62 Python pass**; formatter/EF model/publish API/Worker đạt. Không đổi assertion/timeout, test đồng thời nội bộ
vẫn chạy. Nghiệm thu remote lớn/LFS/Worker crash/volume thật để sau; checklist chưa tick.
Plan tiếp theo **035 — nhiều ứng viên song song (best-of-N)**; chờ người dùng đồng ý.


## Hoàn tất phần triển khai plan 035 (2026-10-19)

Best-of-N opt-in tối đa 3: policy/scorer, workspace riêng cùng SHA, host validation/freeze test/config,
review, giữ chỗ ngân sách nhóm và settlement từng invocation, huỷ/dọn retry, CandidateRun tenant/RLS,
result/SSE/report/retention và cấu hình/tài liệu hoàn tất. Production checkpoint `7c6355c` trước khi tạo
44 test case. Release build 0 warning/error; 2.185 test .NET pass/47 skip, 62 Python pass; format,
model/script và publish API/Worker với 12 prompt đạt. Migration `20261019053236_AddCandidateRuns` chưa
áp DB thật; provider/Worker/sandbox/PR thật và quality evidence vẫn chưa nghiệm thu, giữ checklist ở plan.
Plan tiếp theo: **036 — vòng phản hồi review PR**; chờ người dùng đồng ý.

## Hoàn tất phần triển khai plan 036 (2026-10-20)

Đã pull main trước khi làm (`433bead`), commit từng phase trên main và chốt toàn bộ production/docs ở `ec94d4e` trước khi tạo/sửa test case. Polling PR review/CI mặc định tắt, tenant/project binding, kiểm quyền/head, round budget/approval riêng, host validation/reviewer/repair, commit nối tiếp và receipt/reply bền vững; API/result/SSE, retention, migration RLS và docs đã hoàn tất. Thêm 56 test; Release build 0 warning/error, regression 2.239 pass/47 skip, 62 Python pass; formatter/EF/publish 13 prompt đạt. GitHub/provider, PostgreSQL/RLS và Worker/sandbox triển khai thực để sau theo yêu cầu, checklist chưa tick. Quality evidence gate còn FAIL thiếu `evals/evidence/current.json`, không hạ gate.

Plan tiếp theo: **037 — yêu cầu đa repo**; chờ người dùng đồng ý.
