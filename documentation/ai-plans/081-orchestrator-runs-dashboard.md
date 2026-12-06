# Plan 081: Dashboard theo dõi AI Orchestrator (sơ đồ node, log song song, PowerShell thật)

- **Trạng thái:** done — Phase 0–7 đã gộp vào `main` ngày 2026-12-06 và có test tự động; còn chưa nghiệm thu với một lượt orchestrator thật (xem mục 6)
- **Chỗ lưu:** `documentation/ai-plans/`, nơi chứa plan của chính workspace AI (cùng [plan 080](080-agent-throughput.md)); git theo dõi đầy đủ thư mục này. Là công cụ nội bộ nên không có overview cho khách hàng.
- **Phụ thuộc:** 067 (gọi AI chéo, `ask-ai.ps1`), 080 (gateway, orchestrator, worker). Liên quan: 047 (nhật ký shell, WezTerm).
- **Dự án chạm tới:** chỉ bộ công cụ chung trong `ai/` của workspace: `ai/tools/lib/RunState.ps1`, `ai/hooks/tool-activity-hook.ps1`, `ai/tools/Invoke-AiOrchestrator.ps1`, `ai/tools/Invoke-AiWorker.ps1`, `ai/tools/agent-gateway/` (bỏ trang `/runs`), `ai/tools/Open-RunsDashboard.ps1`, và thư mục mới `ai/tools/runs-dashboard/`. Không chạm repo trong `src/`.

## 1. Mục tiêu

Thay trang `RunsDashboard.html` hiện tại (392 dòng JavaScript thuần, tự hỏi lại server bằng `setInterval`, chạy kèm AgentGateway) bằng một dashboard riêng để theo dõi một lượt Jira/Orchestrator đang chạy. Dashboard cho thấy agent nào đang làm gì dưới dạng sơ đồ node theo thời gian, log của từng agent chạy song song, plan và diff bên cạnh, và một PowerShell thật trong worktree của run để người dùng tự duyệt và chạy lệnh tiếp.

> [!important] Quyết định
> Người dùng chốt ngày 2026-12-06: giao diện viết bằng **TypeScript (React + Vite)**; phần đọc dữ liệu là **một process C# nhỏ tách khỏi AgentGateway** ("reader"), không dùng File System Access API và không dùng file server tĩnh. Lý do: cần cập nhật đẩy tức thì và cần token bảo vệ log lệnh.

## 2. Phạm vi

### Trong phạm vi

Bố cục đã chốt:

```
┌RUNS──┬── sơ đồ node (mỗi agent một làn) ──────┬[Plan][Diff][Chi tiết]┐
│ys-123│ planner (opus)→[read ×6]→[search ×3]→◆   │ ## Bước 2            │
│● yt-…│ executor           (codex)→[write ×3]→●  │ - Sửa PlanChange...  │
│_sess │ [lọc: read search write shell invoke]    │                      │
│      │ ◀━━━━━━━━━━━━━●━━━━━ thanh tua lại       │                      │
│      ├─ planner ──┬─ executor ──┬─ verify ──────┤                      │
│      │ log...     │ log...      │ log...        │                      │
├──────┴────────────┴─────────────┴───────────────┴──────────────────────┤
│ PS worktree\wt-Membership\ys-12383> _                                  │
└────────────────────────────────────────────────────────────────────────┘
```

| Vùng | Hành vi |
|---|---|
| Sidebar | Danh sách run mới nhất trước; trạng thái, bước, dấu `needsDecision` |
| Sơ đồ | Chuỗi theo thời gian, mỗi agent một làn. Thao tác liên tiếp cùng loại gộp thành một node có số đếm. Node model lấy từ event và `activeAgents` |
| Tính năng sơ đồ | Bấm node xem chi tiết; node mới nhất nhấp nháy và sơ đồ tự cuộn theo; thanh tua lại theo thời gian; lọc theo loại (model, read, search, write, shell, invoke) |
| Log | Mỗi agent một cột song song dưới sơ đồ, đọc từ `live\*.log`, giữ mã màu ANSI |
| Panel phải | Tab Plan (Markdown), Diff (theo file, của worktree), Chi tiết node; banner `needsDecision` có nút copy `actionCommand` |
| PowerShell | Shell thật, mỗi run một shell mở trong worktree của run (không có worktree thì ở thư mục workspace); đổi run vẫn giữ shell và lịch sử của run cũ |
| Đường chia | Kéo được giữa sơ đồ/log và giữa vùng giữa/panel phải; nhớ kích thước bằng `localStorage` |

### Ngoài phạm vi

- Nút duyệt hay chạy lệnh tự động trên giao diện. Duyệt được làm bằng cách copy `actionCommand` rồi chạy trong PowerShell ở dưới.
- Truy cập từ máy khác: reader chỉ nghe `127.0.0.1`.
- Ghi activity từng thao tác cho agy, Copilot, Cursor, opencode (chỉ Claude và Codex trong plan này).
- Gộp vào dashboard Angular của AI-Tool-Management (plan 009/050).

## 3. Hiện trạng (đọc từ code ngày 2026-12-06)

- `ai/tools/lib/RunState.ps1` ghi `state.json` (ghi đè nguyên file), `events.jsonl`, `activity.jsonl`, `plan.md`, `live\*.log` dưới `AI_RUNS_DIR` hoặc `%LOCALAPPDATA%\AiKit\runs`. `Add-AiToolActivity` đọc rồi ghi lại `state.json` **không khóa**, nên các tool call song song có thể ghi đè `activityCount`.
- `ai/hooks/tool-activity-hook.ps1` chỉ chạy trong Claude, gán `ai = $env:AI_CALLER` hoặc `claude`, không biết model. Run nào không xác định được thì rơi vào run active gần nhất trong 12 giờ, nên phiên không liên quan có thể lọt vào run của task Jira.
- `Invoke-AiOrchestrator.ps1` ghi `activeAgents` (planner, helper, executor, verify) với `target`, `model`, `effort`, `liveLog`. Codex khi làm executor chỉ để lại log thô, không có activity theo từng thao tác.
- `ai/tools/agent-gateway/src/RunsStore.cs` + `Server.cs` (HttpListener) phục vụ `/runs` và `/api/runs*` kèm bearer token; đọc file với `FileShare.ReadWrite`, chặn path traversal.
- Đã gặp ngày 2026-12-06: tiến trình con của Claude desktop và terminal của người dùng thấy hai bản `%LOCALAPPDATA%` khác nhau (nghi do chuyển hướng AppData của app đóng gói). Đã đặt biến user `AI_RUNS_DIR=C:\Users\phung\.aikit\runs` để tránh.

## 4. Thiết kế

```
ai/tools/runs-dashboard/
  schema/          state.schema.json, event.schema.json, activity.schema.json (nguồn duy nhất của format)
  server/          RunsReader.csproj (.NET 10, ASP.NET Core minimal API)
  web/             React + Vite + TypeScript; build ra web/dist, reader phục vụ như file tĩnh
  scripts/         Start-RunsDashboard.ps1, Build-RunsDashboard.ps1
  tests/
```

- **Reader:** liệt kê run, đọc state/event/activity/plan/live log (giữ logic an toàn của `RunsStore.cs`); `GET /api/stream` (SSE) đẩy thay đổi nhờ `FileSystemWatcher`; `GET /api/runs/{id}/diff` chạy git **qua `ai/tools/git/Invoke-Git.ps1`**, không gọi `git` trực tiếp; `GET /api/runs/{id}/pty` (WebSocket) nối PowerShell thật.
- **Bảo vệ:** chỉ nghe `127.0.0.1`; mọi `/api/*` cần token (đọc từ file per-user, đưa vào trang qua `#token=` như hiện nay); kiểm `Host` là `127.0.0.1:<port>` hoặc `localhost:<port>` và `Origin` khớp, để chặn website khác qua DNS rebinding; WebSocket kiểm cả token lẫn `Origin`.
- **Giao diện:** `@xyflow/react` + `dagre` cho sơ đồ theo làn, `@xterm/xterm` cho cột log và PowerShell, `marked` cho plan, `@monaco-editor/react` cho diff. Kiểu TypeScript sinh từ `schema/`.
- **Gộp node:** nhóm các activity liên tiếp cùng `ai` + `category` thành một node (đếm số lần, giữ danh sách target); node model là mốc `phase/agent/model` trong `events.jsonl`. Thanh tua lại lọc theo `ts`.

> [!warning] Cảnh báo
> PowerShell thật trong dashboard chạy **mọi lệnh** với quyền của người dùng. Các guard git/build/db/search hiện chỉ là hook của Claude, nên **không áp lên lệnh gõ ở đây**. Người dùng đã chấp nhận điều này ngày 2026-12-06. Ai lấy được token (file trong thư mục người dùng) sẽ chạy được lệnh; vì vậy token, `127.0.0.1`, kiểm `Origin`/`Host` là bắt buộc, không phải tùy chọn.

## 5. Phase

### Phase 0 — Hợp đồng dữ liệu và ghi an toàn (độ phức tạp 3)

- Viết `schema/*.json` cho state, event, activity. Thêm trường `agentRole`, `model` (có thể null) vào activity; `schemaVersion` vào state.
- `RunState.ps1`: khóa đọc-sửa-ghi `state.json` bằng named mutex theo runId (chạy được trên Windows PowerShell 5.1 và PowerShell 7); `Append-JsonlLine` giữ nguyên.
- `tool-activity-hook.ps1`: chỉ gán vào run active khi `cwd` nằm trong worktree của run đó (`_active.json` có `worktree`); còn lại vào `_session`.
- **Kiểm chứng:** `pwsh -NoProfile -File ai/tools/tests/Test-RunState.ps1` (mới): 20 job song song gọi `Add-AiToolActivity` → `activityCount` = 20; mọi dòng hợp lệ theo schema; một `cwd` ngoài worktree không vào run Jira.

### Phase 1 — Activity của Codex executor (độ phức tạp 4)

- Khi chạy Codex qua `Invoke-AiWorker.ps1`/orchestrator, đọc luồng sự kiện JSON của `codex exec` và ghi activity (`ai = codex`, `agentRole = executor`) theo cùng schema; vẫn ghi log thô vào `live\`.
- Nếu không có luồng JSON: sau khi executor xong, suy node write từ danh sách file đổi trong worktree (qua `Invoke-Git.ps1`).

> [!question] Câu hỏi mở
> `codex exec` bản 0.170.0 có cờ xuất sự kiện JSON theo từng thao tác không, và format ra sao? Registry hiện chỉ ghi `--output-last-message`. Phải chạy `codex exec --help` để xác nhận trước khi chọn cách chính hay cách dự phòng.

- **Kiểm chứng:** test với CLI giả trong `ai/tools/tests/` phát luồng JSON mẫu → `activity.jsonl` có node read/write/shell với `ai = codex`; một lượt orchestrator thật `-DryRun` không lỗi.

### Phase 2 — Reader C# (độ phức tạp 3)

- Tạo `server/RunsReader.csproj`: endpoint đọc như `RunsStore.cs` hiện có, SSE `/api/stream`, `/api/runs/{id}/diff`, phục vụ `web/dist`, token, kiểm `Host`/`Origin`, cổng mặc định 8766.
- **Kiểm chứng:** `pwsh -NoProfile -File ai/tools/runs-dashboard/tests/Test-RunsReader.ps1`: không token → 401; `Origin` lạ → 403; `Host` lạ → 403; `../` trong runId → 404; ghi thêm một dòng activity → client SSE nhận sự kiện trong 2 giây.

### Phase 3 — PowerShell thật qua ConPTY (độ phức tạp 4)

- WebSocket `/api/runs/{id}/pty`: một tiến trình `pwsh` mỗi run, `cwd` là worktree của run; đổi run không giết shell; đóng shell sau 60 phút không dùng; đổi kích thước theo terminal của trình duyệt.
- Ghi mỗi dòng lệnh người dùng gửi vào nhật ký shell audit (`%LOCALAPPDATA%\AiKit\audit`, hoặc `AI_SHELL_AUDIT_DIR`) với `source = runs-dashboard`, đã che bí mật bằng `Hide-Secret`.

> [!question] Câu hỏi mở
> Dùng thư viện ConPTY nào cho .NET 10 (tự P/Invoke `CreatePseudoConsole` hay một package có sẵn)? Chưa kiểm repo hay NuGet; chốt ở đầu phase.

- **Kiểm chứng:** test tích hợp mở WebSocket có token, gửi `Get-Location` → nhận đường dẫn worktree; gửi `exit` → shell đóng và mở lại được; thiếu token hoặc sai `Origin` → bị từ chối trước khi tạo tiến trình.

### Phase 4 — Khung giao diện (độ phức tạp 3)

- `web/`: Vite + React + TypeScript, kiểu sinh từ `schema/`, client SSE, bố cục 5 vùng với đường chia kéo được, sidebar run.
- **Kiểm chứng:** `npm run build` và `npm run typecheck` trong `web/` đạt; mở dashboard với thư mục run mẫu trong `tests/fixtures/` → sidebar hiện đúng số run, chọn run đổi URL (`#run=<id>`).

### Phase 5 — Sơ đồ node (độ phức tạp 4)

- Làn theo agent, gộp node, node model, nhấp nháy node mới nhất, bấm node → panel Chi tiết, lọc theo loại, thanh tua lại.
- **Kiểm chứng:** test đơn vị (Vitest) cho hàm gộp node: 243 activity mẫu thành số node dự kiến; tua về một mốc thời gian chỉ còn node trước mốc đó. Kiểm tay: run mẫu có 4 agent hiển thị 4 làn.

### Phase 6 — Log, panel phải và PowerShell trên giao diện (độ phức tạp 3)

- Cột log `xterm.js` theo `activeAgents`, tự cuộn khi đang ở cuối; tab Plan, Diff (Monaco, theo file), Chi tiết; banner `needsDecision` + nút copy; terminal dưới cùng nối Phase 3.
- **Kiểm chứng:** với một lượt orchestrator `-StopAfterPlan` thật: plan hiện ở tab Plan, banner hiện, copy `actionCommand` rồi chạy trong PowerShell ở dưới → run chuyển bước và sơ đồ cập nhật không cần tải lại trang.

### Phase 7 — Đóng gói và chuyển đổi (độ phức tạp 2)

- `Build-RunsDashboard.ps1` (build web + reader), `Start-RunsDashboard.ps1` (chạy reader, mở trình duyệt với `#token=`), sửa `Open-RunsDashboard.ps1` trỏ sang reader; bỏ `/runs`, `/api/runs*`, `RunsStore.cs`, `RunsDashboard.html` khỏi AgentGateway và test `Test-GatewayRunsDashboard.ps1`; cập nhật `ai/README.md`, README gateway, skill `jira-task` mục "Live visibility".
- **Kiểm chứng:** `pwsh -NoProfile -File ai/tools/agent-gateway/tests/Test-GatewayCallGuard.ps1` vẫn đạt; gateway trả 404 cho `/runs`; `Start-RunsDashboard.ps1` từ một terminal mới mở được dashboard có dữ liệu.

## 6. Tiêu chí hoàn thành

- [x] Schema là nguồn duy nhất; PowerShell, C# và TypeScript cùng đọc theo nó (`ai/tools/runs-dashboard/schema/`, kiểu TS sinh bằng `npm run gen:types`).
- [x] 20 tool call song song không làm mất số đếm `activityCount` (`ai/tools/tests/Test-RunState.ps1`, PowerShell 7 và 5.1).
- [x] Hoạt động của phiên không liên quan không còn lọt vào run Jira (cùng test, nhóm d).
- [ ] Làn executor Codex có node read/write/shell (hoặc ít nhất node write suy từ diff, nếu Codex không có luồng sự kiện).
- [x] Sơ đồ, log và plan cập nhật trong vòng 2 giây sau khi file đổi, không cần tải lại (SSE kiểm trong `Test-RunsReader.ps1`; sơ đồ tự cập nhật đã thấy trên trình duyệt).
- [x] PowerShell dưới cùng chạy trong worktree của run, mỗi run một shell, mọi dòng lệnh được ghi audit (`Test-RunsReaderPty.ps1`, 17/17).
- [x] Thiếu token, sai `Origin` hoặc sai `Host` đều bị từ chối, kể cả với WebSocket (`Test-RunsReader.ps1`, `Test-RunsReaderPty.ps1`).
- [x] AgentGateway không còn phục vụ dashboard; tài liệu trỏ sang lệnh mới (gateway build 0 cảnh báo, `Test-GatewayCallGuard.ps1` đạt).
- [ ] Chạy được khi khởi động từ terminal của người dùng lẫn từ phiên Claude (cùng `AI_RUNS_DIR`).

> [!warning] Chưa kiểm chứng
> - **Đã kiểm:** build reader và web, 17 test Vitest, `Test-RunState.ps1`, `Test-CodexEvents.ps1`, `Test-AiOrchestrator.ps1`, `Test-AiWorkerAudit.ps1`, `Test-RunsReader.ps1` (10/10), `Test-RunsReaderPty.ps1` (17/17), `Test-GatewayCallGuard.ps1`, `Test-KitPortability.ps1` (0 phát hiện mới); mở trang trên trình duyệt với run `_session`: sơ đồ 650+ thao tác, tab Detail, PowerShell chạy lệnh thật.
> - **Chưa kiểm:** một lượt `Invoke-AiOrchestrator.ps1` thật (làn planner/executor/verify, cột log song song, banner `needsDecision`, tab Diff có worktree) và node của Codex từ `codex exec --json` thật — parser mới kiểm với mẫu sự kiện, định dạng thật của Codex 0.169 chưa đối chiếu.
> - **Chưa kiểm:** khởi động từ terminal của người dùng sau khi khởi động lại Claude desktop để `AI_RUNS_DIR` có hiệu lực cho cả hai phía.

## 7. Rủi ro

| Rủi ro | Mức | Giảm thiểu |
|---|---|---|
| PowerShell thật bị website khác hoặc tiến trình khác điều khiển | Cao | Token bắt buộc, chỉ `127.0.0.1`, kiểm `Host` và `Origin` cả HTTP lẫn WebSocket; test Phase 2–3 cho từng trường hợp từ chối |
| Lệnh gõ trên dashboard bỏ qua guard git/build/db | Trung bình | Người dùng đã chấp nhận; ghi audit mọi dòng lệnh; ghi rõ trong overview và README |
| Hai tiến trình thấy hai thư mục AppData khác nhau | Trung bình | Dùng `AI_RUNS_DIR` ngoài AppData; reader hiện `runsRoot` trên giao diện để dễ phát hiện lệch |
| Thêm npm vào bộ công cụ vốn chỉ có PowerShell/.NET | Trung bình | Chỉ cần npm khi sửa giao diện; `web/dist` build sẵn do `Build-RunsDashboard.ps1` tạo |
| Format sự kiện của Codex đổi giữa các phiên bản | Trung bình | Bộ chuyển đổi riêng có test với mẫu; lỗi đọc thì rơi về cách suy từ diff |
| `activity.jsonl` lớn làm sơ đồ chậm | Thấp | Reader chỉ trả phần đuôi (mặc định 1000 dòng) và tải thêm khi tua lại; gộp node trước khi vẽ |
| ConPTY trên .NET chưa có thư viện phù hợp | Trung bình | Chốt ở đầu Phase 3; phương án cuối là tự P/Invoke `CreatePseudoConsole` |

## 8. Diagram

Chưa vẽ (vẽ sau theo yêu cầu).

## 9. Nhật ký thay đổi

- 2026-12-06: tạo plan (draft) từ các lựa chọn giao diện người dùng đã chốt trong phiên.
- 2026-12-06: chuyển từ `documentation/plans/not-done/081-...` sang `ai-project/docs/` để git theo dõi được; bỏ overview khách hàng theo cách của plan 080.
- 2026-12-06: chuyển sang `documentation/ai-plans/` (thư mục plan của workspace AI, được mở trong `.gitignore`) theo quyết định người dùng.
- 2026-12-06: triển khai bằng điều phối (Claude điều phối; Sonnet làm Phase 0, 1, 3, 7; Codex làm Phase 2, 4, 5, 6), làm thẳng trên `main` theo quyết định người dùng. Câu hỏi mở Phase 1 đã có lời giải: Codex 0.169 có `codex exec --json`. Câu hỏi ConPTY: tự P/Invoke kernel32, không dùng package.
- 2026-12-06: sửa thêm ngoài phase: sandbox Windows của Codex không mở được `pwsh` cài theo user nên `Invoke-AiWorker.ps1` bỏ các mục PATH đó cho tiến trình codex; bộ lọc HTML của tab Plan chuyển sang danh sách URL an toàn; `Start-RunsDashboard.ps1` không chuyển hướng output của reader (tránh treo người gọi); reader gửi `Cache-Control: no-cache` cho trang; `Test-KitPortability.ps1` bỏ qua `node_modules`, `bin`, `obj`, `dist`.
