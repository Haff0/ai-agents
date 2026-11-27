# Plan 080: làm việc với nhiều agent hiệu quả hơn

> **Trạng thái:** done (2026-11-27) — Phase 0 đến 5 đã làm và gộp vào `main` (PR #3, #4); gateway đã chuyển vào kit và chạy lại từ vị trí mới. Việc còn lại là các khoản chưa kiểm chứng ở mục "Còn lại sau plan".
> **Chỗ lưu:** file này nằm ở `ai-project/docs/` vì `documentation/**` không được git theo dõi (chỉ giữ cây thư mục và README) và máy này không có file plan nào khác. Plan này là công cụ nội bộ của workspace, nên không có overview cho khách hàng.
> **Phụ thuộc:** gateway `ai/tools/agent-gateway` (đã chạy), `ai/rules/agent-usage.md`, `ai-project/work-split.md`.

## Mục tiêu

Giảm tải cho phiên Claude tương tác: Claude chỉ điều phối, đọc diff, review và quyết định; việc viết code và các câu hỏi độc lập chạy ở nhiều agent cùng lúc, theo một bộ quy tắc, một nơi khai báo tài khoản và một nhật ký.

## Hiện trạng (kiểm 2026-11-27)

- Hai đường gọi AI tồn tại song song: đường A (`ask-ai.ps1` chỉ đọc, `Invoke-AiWorker.ps1` ghi code trong worktree) và đường B (gateway HTTP `127.0.0.1:8765`, chữ vào chữ ra). Mô tả: `ai/tools/agent-gateway/FLOW.md`.
- Gateway không có `AI_CALL_DEPTH`/`AI_CALLER`, nhật ký riêng ở `%LOCALAPPDATA%\AgentGateway\usage.jsonl`; tài khoản codex khai báo ở cả `gateway.json` và `registry.local.json`.
- Claude phụ (`claude-agent`, `claude-work`) đã bỏ; người viết code còn lại là pool codex. Phân công cũ ở `work-split.md` đã lỗi thời (sửa ở Phase 0).
- Tầng miễn phí của gateway chỉ nhận dữ liệu `Public`; code và ticket của dự án là `Internal`, nên tầng này không giúp việc thật.

## Phạm vi

Trong: tài liệu và quy tắc, gateway (nhận người gọi và độ sâu, ghi nhật ký chung), script chạy nhiều worker, chọn route theo độ khó, bảng theo dõi, một lần chạy thử. Ngoài: sửa code ứng dụng của các dự án được bao bọc, thêm nhà cung cấp mới, đưa gateway ra ngoài `127.0.0.1`, cho agent tự gọi agent khác.

> [!important] Quyết định
> Gateway là cửa chính cho việc **chỉ-đọc, nhiều việc cùng lúc**; `ask-ai.ps1` là cửa cho một câu hỏi có che bí mật; `Invoke-AiWorker.ps1` là cửa **duy nhất để ghi code**. Codex được ghi code theo plan qua worker (sandbox `workspace-write`, mỗi worker một worktree, không push), kiểm tra bằng review chéo. Người dùng đồng ý 2026-11-27.

## Các phase

| # | Phase | Việc chính | Kiểm chứng | Độ phức tạp |
|---|---|---|---|---|
| 0 | Dọn cho thống nhất | Thêm mục "Gateway" vào `agent-usage.md`, hàng mới trong `agent-orchestrator`, dòng trong `ai/README.md`; sửa chỗ còn nhắc `director/`; viết lại `work-split.md` theo tài khoản hiện có; đồng nhất model codex (`gpt-6-luna`, cả hai tên đều chạy) | `Test-AiSetup.ps1` ok; `grep director/` trong `documentation/plans/README.md` không còn; gọi gateway với cả hai tên model đều `ok` | 1 |
| 1 | Một cửa vào | `Invoke-Gateway.ps1` gửi `X-Ai-Caller` và `X-Ai-Depth` (từ `AI_CALLER`, `AI_CALL_DEPTH`); `Server.cs` từ chối khi độ sâu >= 1 (403) và ghi `caller` vào `usage.jsonl`; ghi thêm một dòng `cross-ai-call` vào nhật ký audit chung; sửa README gateway | Test của gateway (cần người dùng cho phép build/test); gọi với `AI_CALL_DEPTH=1` trả 403; dòng `caller` có trong log | 3 |
| 2 | Chạy code song song | Script mới `Invoke-AiWorkerBatch.ps1`: đọc danh sách việc (target, worktree, brief, tier), kiểm tối đa 4 việc và mỗi worktree một việc, chạy các `Invoke-AiWorker.ps1` cùng lúc, in mảng kết quả; tùy chọn stage và commit một dòng thay cho codex (sandbox không tạo được `index.lock`) | `-DryRun` với 3 việc; chạy thật 2 việc trong 2 worktree bỏ đi, diff đúng phạm vi | 3 |
| 3 | Chọn route theo độ khó | `Get-AgentRoute.ps1 -Tier -Sensitivity` in danh sách target theo `routes` trong `registry.local.json`; quy tắc: dữ liệu `Internal` không bao giờ vào tầng miễn phí, T3-T4 và tích hợp ở lại phiên Claude; ghi bảng quy tắc vào skill `complexity-triage` và `agent-orchestrator` | Chạy script với từng tổ hợp, đối chiếu bảng; `Test-AiSetup.ps1` ok | 2 |
| 4 | Một bảng theo dõi | `Get-AgentUsage.ps1` gộp `usage.jsonl` của gateway, bản ghi `cross-ai-call` của `ask-ai.ps1` và kết quả worker (thêm một dòng nhật ký vào `Invoke-AiWorker.ps1`); in lượt gọi, lỗi hạn mức và lần cuối thành công theo tài khoản và ngày | Chạy sau khi đã có dữ liệu từ Phase 1 và 2; số liệu khớp `status` của gateway | 3 |
| 5 | Chạy thử một phase thật | Chọn một bước nhẹ (ví dụ 056 Phase 6 nếu repo dự án có sẵn; không thì một việc nhỏ trong workspace này): `codex-agent` viết trong worktree, `agy` review chỉ-đọc, Claude đọc diff và gộp. Ghi thời gian, số vòng sửa, token | Bảng số đo trong log; quyết định có mở sóng 2 của `work-split.md` hay không | 2 |

Thứ tự: 0 và 1, rồi 2, rồi 3 và 4, cuối cùng 5. Phase 5 có thể chạy sớm với Phase 2 xong, trước 3 và 4, để đo sớm.

## Tiêu chí hoàn thành

- [x] Phase 0: tài liệu thống nhất (ghi ở nhật ký thay đổi).
- [x] Gateway từ chối lời gọi lồng nhau và ghi người gọi (Phase 1, làm 2026-11-27; test `ai/tools/agent-gateway/tests/Test-GatewayCallGuard.ps1` 10/10; bản chạy nền ở cổng 8765 vẫn là bản cũ cho đến khi build lại và khởi động lại tác vụ).
- [x] Chạy được 3 worker song song, mỗi worker một worktree, kết quả trong một lệnh (Phase 2, 2026-11-27: `-DryRun` 3 việc ok; chạy thật 2 worker codex song song 38 giây, mỗi việc 30–37 giây, `-Commit` tạo đúng một commit một file mỗi worktree).
- [x] Có một lệnh in route theo độ khó và mức dữ liệu (Phase 3, 2026-11-27: `ai/tools/Get-AgentRoute.ps1`, 11 kiểm tra tự động ở `ai/tools/tests/Test-AgentRoute.ps1` đều qua).
- [x] Một lệnh cho thấy lượt gọi và lỗi hạn mức mọi tài khoản (Phase 4, 2026-11-27: `Get-AiUsageReport.ps1` gộp ba đường; `ai/tools/tests/Test-AiUsageReport.ps1` 7/7; chạy thật 1 `/run`, 1 `/fanout` hai việc và 1 lần bị chặn qua gateway tạm).
- [x] Một việc thật đã chạy qua đường mới, có số đo (Phase 5, 2026-11-27; việc nhỏ, chưa phải một phase nặng của plan 056/073; số đo ở nhật ký dưới).
- [x] Không còn hai nơi khai báo tài khoản hoặc model lệch nhau (2026-11-27: vẫn hai nơi khai báo, nhưng `Test-AgentConfigDrift.ps1`, chạy trong `Test-AiSetup.ps1`, báo lệch model T2, `CODEX_HOME`, base CLI và alias thiếu; 10/10 test, và cấu hình thật của máy này khớp).

## Rủi ro

| Rủi ro | Mức | Giảm thiểu |
|---|---|---|
| Codex chưa từng viết phase nặng, chất lượng chưa đo | Cao | Phase 5 đo trước; việc nặng ở lại phiên Claude; review chéo bằng `agy` |
| Codex không `git commit` được trong sandbox | Trung bình | Phase 2 stage và commit thay; luôn đọc diff trước |
| Gateway cho gọi lách quy tắc một tầng và không rõ người gọi | Trung bình | Phase 1; trong lúc chờ, chỉ phiên chính gọi gateway (`agent-usage.md`) |
| Dữ liệu `Internal` lọt vào tầng miễn phí | Cao | Chính sách của gateway chặn theo mức; Phase 3 không cho route đó; không hạ `--sensitivity` để lọt |
| Hết hạn mức giữa chừng làm worker dừng dở | Trung bình | Worker commit nhỏ; Phase 4 cho thấy hạn mức; orchestrator đổi target |
| Hai tiến trình gateway ghi đè trạng thái circuit (README ghi nhận) | Thấp | Chỉ dùng `Invoke-Gateway.ps1` khi server chạy |

## Còn lại sau plan

> [!question] Còn lại sau plan
> Các câu hỏi mở ban đầu đã được quyết (build/test được phép; gateway thuộc kit và đã chuyển vào `ai/tools/agent-gateway/`, pack `gateway`; OpenRouter tạm ra khỏi `free-pool`, combo `openrouter-auto` giữ lại để thử lại sau). Việc còn lại cần bằng chứng hoặc quyết định của người dùng:
> 1. **Phase nặng thật:** chưa có phase nặng (056, 073) nào chạy qua đường mới. Plan 056 thuộc repo dự án không có ở máy này. Bằng chứng mới chỉ là vài việc T2 một file; sóng 2 của `work-split.md` là bản thử có điều kiện.
> 2. **Chưa thử:** worker `claude`, nhiều worker sửa chồng file, `agy` review ở đợt thử 2.
> 3. **Chi phí:** worker và các tài khoản codex ngoài `codex` chưa báo token; bản ghi không có hạn mức còn lại, chỉ có lỗi đã xảy ra.
> 4. **OpenRouter:** lỗi HTTP 400 chưa rõ nguyên nhân; thử lại khi cần.
> 5. **Dọn:** worktree cũ `.claude/worktrees/agent-throughput` và ba nhánh remote (`worktree-agent-throughput`, `plan-080-gateway-to-kit`, `worktree-generalize-agents`); `.kit-install.json` lệch so với ai-kit cần người dùng cho phép đồng bộ.
## Nhật ký thay đổi

- 2026-11-27: hoàn tất plan. Kéo `main` về root, chuyển `gateway.json`, `.env`, `external/`, `bin/`, `obj/` sang `ai/tools/agent-gateway/`, đăng ký lại tác vụ `AgentGateway`. Kiểm trên máy thật: `/status` ok, `AI_CALL_DEPTH=1` bị từ chối `depth-exceeded`, một lời gọi thật ở độ sâu 0 trả `OK`, audit ghi cả hai, `Get-AgentRoute.ps1` đọc `gateway.json` thật. Thêm `Test-AgentConfigDrift.ps1` (đóng mục tiêu "không lệch cấu hình").
- 2026-11-27: viết plan sau khi đánh giá luồng agent; Phase 0 làm cùng lúc (docs, `work-split.md`, model `gpt-6-luna`).
- 2026-11-27: bước tiếp theo (nhánh `plan-080-gateway-to-kit`, từ `main` sau PR #3).
  - Chuyển `tools/agent-gateway` vào `ai/tools/agent-gateway` làm pack tùy chọn `gateway` trong `ai/kit.json` (mã .NET, README nhắc repo ngoài nên không thể vào lõi portable). Sửa đường dẫn tương đối và các tham chiếu; build và `Test-GatewayCallGuard.ps1` 10/10 ở vị trí mới. File ignore của máy (`gateway.json`, `.env`, `external/`, `bin/`, `obj/`) ở root checkout phải chuyển tay.
  - Chạy lại `-Commit` với codex thật qua git gateway (hai tài khoản song song, 147 giây, hai commit đúng): đạt.
  - Mở sóng 2 có điều kiện (`work-split.md`). Thử bằng hai việc T2 thật: `Test-GatewayAudit.ps1` (`codex-work`) và `Test-AiWorkerAudit.ps1` (`codex-agent`, dùng `codex` giả). Test bắt được hai lỗi thật của mình ở `Invoke-AiWorker.ps1`: `error` thành chuỗi rỗng, và `promptChars` đo cả đoạn hướng dẫn thêm vào; đã sửa (đo brief gốc, `error` null).
- 2026-11-27: merge `main` về nhánh (hai xung đột: `kit-notes.md`, `Invoke-AiWorker.ps1`, giữ cả hai bên). Quy tắc mới của main: script workspace không gọi `git` thẳng. `Invoke-AiWorkerBatch.ps1` và `Test-AiWorkerBatch.ps1` chuyển sang `Invoke-GatedGit`; test bỏ `git clone` (gateway luôn từ chối) và dùng worktree tạm của repo này với `branch -d`. Chuỗi add, diff --cached, commit của batch kiểm qua gateway: đúng, loại file trả lời của worker. Chưa chạy lại commit với codex thật sau thay đổi này.
- 2026-11-27: Phase 5 (thí điểm). Việc: viết `ai/tools/tests/Test-AiWorkerBatch.ps1`, test còn thiếu của `Invoke-AiWorkerBatch.ps1` (kiểm thật, không phải việc dựng sẵn). Plan 056 thuộc repo dự án không có ở máy này nên không chọn được.
  - Viết: `codex-agent` (T2) qua batch, `-Commit`: 150 giây, 1 file mới 113 dòng, brief 2456 ký tự, thoát 0. Worker không báo token.
  - Kiểm: codex tự báo không chạy được test (sandbox chặn `git clone` phụ). Orchestrator chạy: 8/10. Hai lỗi do hàm `Job` nhận đối số theo vị trí nên `commitMessage` rơi vào `promptFile`; script được test không có lỗi.
  - Review: `agy` qua `ask-ai.ps1 -WorkDir`. Lần 1 thất bại 47 giây `empty-answer` (agy cố chạy lệnh shell, chế độ không tương tác từ chối); lần 2 sau khi dặn "chỉ dùng công cụ đọc file": 321 giây, 5 lỗi, tất cả đúng (gồm hai lỗi trên, `$args` bị ghi đè, môi trường không được khôi phục, thiếu `--force` khi dọn). Không có báo động giả.
  - Sửa: 1 vòng, 5 chỗ nhỏ do Claude áp dụng; sau đó 10/10, không để lại nhánh hay thư mục tạm.
  - Kết luận: đường mới chạy được từ đầu đến cuối với việc T2 một file. Giá trị chính là review chéo (tìm đúng lỗi mà người viết bỏ sót), không phải tốc độ: tổng gần 9 phút cho một file nhỏ. Chưa có bằng chứng cho phase nặng; `work-split.md` giữ cảnh báo, sóng 2 chỉ nên mở cho việc T1/T2 có brief tự đủ, và orchestrator phải chạy test.
- 2026-11-27: Phase 4. Mở rộng `Get-AiUsageReport.ps1` thay vì viết `Get-AgentUsage.ps1` mới (đã có sẵn, chỉ thiếu hai đường). `Invoke-AiWorker.ps1` ghi bản ghi `via=worker`; `Invoke-Gateway.ps1` ghi một bản mỗi lần thử nhà cung cấp. Chạy thật tìm ra hai lỗi của tôi, đã sửa: biến `$body` che tham số `$Body` (độ dài prompt luôn 0), và phản hồi `/fanout` dùng khóa `results` chứ không phải `jobs`. Giới hạn: worker và tài khoản codex ngoài `codex` chưa báo token; bản ghi không có số hạn mức còn lại, chỉ có lỗi đã xảy ra.
- 2026-11-27: Phase 3. `Get-AgentRoute.ps1` + mục "Chọn đường theo độ khó và mức dữ liệu" trong `agent-usage.md`; overlay mẫu thêm route `implement` và `agy` vào `review` (overlay máy này cũng đã sửa, file không được git theo dõi). Test tự động: `ai/tools/tests/Test-AgentRoute.ps1` (registry và gateway giả, 11/11).
- 2026-11-27: Phase 2. Thêm `ai/tools/Invoke-AiWorkerBatch.ps1`. Kiểm: đầu vào xấu bị từ chối trước khi chạy (5 việc, trùng worktree, trùng id, độ sâu 1, không đúng dạng worktree). Hai lỗi tự tìm ra khi chạy thật và đã sửa: biến `$commit` ghi đè công tắc `-Commit`; `diffStat` của worker không thấy file mới nên báo cáo có thêm `changed`. Chưa kiểm: chạy với tài khoản `codex-work`/`codex-agent` (máy không có `registry.local.json` trong worktree này), worker `claude`, và việc nhiều worker sửa chồng file.
- 2026-11-27: Phase 1. `CallGuard.cs`, `X-Ai-*` trong `Server.cs`, `caller` trong `UsageLog`, bản ghi audit trong `Invoke-Gateway.ps1`; sửa lỗ hổng lời gọi bị chặn vì prompt quá dài không được ghi log. Bản ghi audit ghi trước khi in kết quả để cắt pipeline không làm mất nó.
