# Plan 083: Nâng cấp pipeline ghi log, định tuyến run và streaming cho Runs Dashboard

- **Trạng thái:** in-progress — đã hoàn tất toàn bộ mã nguồn và 10 file test của Phase 0–11; đã kiểm tra bằng đọc mã nguồn, chưa chạy build/test (chờ người dùng cho phép chạy `Build-RunsDashboard.ps1` và bộ test theo `ai/rules/build-test.md`)
- **Chỗ lưu:** `documentation/ai-plans/`, nơi chứa plan của chính workspace AI (cùng [plan 080](080-agent-throughput.md), [plan 081](081-orchestrator-runs-dashboard.md) và [plan 082](082-token-diet.md)); git theo dõi đầy đủ thư mục này. Là công cụ nội bộ nên không có overview cho khách hàng.
- **Phụ thuộc:** 067 (`ask-ai.ps1`), 080 (gateway, orchestrator, worker), 081 (`RunState.ps1`, `RunsReader`, dashboard), 082 (`Publish-RootRepo.ps1`, đo token). Liên quan: 047 (nhật ký shell audit).
- **Dự án chạm tới:** chỉ bộ công cụ chung của workspace: `ai/hooks/`, `ai/tools/`, `ai/tools/runs-dashboard/`, `.claude/settings.json`. Không chạm repo trong `src/`.

## 1. Mục tiêu

Giải quyết triệt để 4 hạn chế của pipeline ghi và đọc log cho Runs Dashboard sau plan 081 theo đúng thứ tự ưu tiên:
1. **Tốc độ đọc & streaming (Ưu tiên 1):** chuyển từ đọc lại nguyên file sang đọc tăng dần theo byte-offset, sửa lỗi mất sự kiện cuối và tràn buffer của `FileSystemWatcher`, chấm dứt hiện tượng nháy/reset `xterm.js` khi `live/*.log` vượt 60 KB.
2. **Giảm tải writer & ghi kết quả thực thi (Ưu tiên 2):** bỏ bước đọc-sửa-ghi `state.json` ở mỗi tool call, bổ sung `verdict` của guard ở `PreToolUse`, thêm `PostToolUse` đo `durationMs` + `status`, mở tùy chọn HTTP ingest nội bộ và hiển thị node lỗi/bị chặn trên sơ đồ.
3. **Độ phủ đa AI (Ưu tiên 3):** ghi activity trực tiếp từ các gateway dùng chung (`Invoke-Git`, `Invoke-DbQuery`, `ask-ai`, `Invoke-AiWorker`), bổ sung stream parser cho CLI họ Claude và bộ thu thập nền (`TranscriptCollector`) đọc từ file transcript của Codex/Claude/Antigravity để không còn phụ thuộc riêng vào hook của Claude.
4. **Định tuyến `runId` & vòng đời dữ liệu (Ưu tiên 4):** hỗ trợ đầy đủ cả Jira task lẫn Plan task, giữ sticky `sessionId → runId` khi chạy nhiều task song song mà không làm bẩn `git status` của worktree, tách `_session` theo ngày và tự động xoay/dọn log cũ.

> [!important] Quyết định
> Để chạy **10 worker đồng thời** không xung đột Git hay ghi đè file: **Phase 0** khóa trước toàn bộ JSON schema, kiểu TypeScript sinh tự động và DTO/interface C# dùng chung; **Phase 1–10 (Wave 1)** có tập file hoàn toàn rời nhau (không một file nào xuất hiện ở hai phase) kèm file test riêng; **Phase 11 (Wave 2)** mới nối 4 entrypoint đăng ký chung và chạy toàn bộ bộ kiểm thử.

## 2. Phạm vi

### Trong phạm vi

| Nhóm ưu tiên | Hạng mục | Phase |
|---|---|---|
| Nền tảng hợp đồng | Mở rộng `activity.schema.json`, kiểu TS/C# cho byte-offset slice, SSE `resync` và DTO ingest | 0 |
| Ưu tiên 1 — Streaming & Byte-offset | Singleton `ChangeStream`, trailing-edge debounce, `watcher.Error` recovery; đọc `jsonl` và `live/*.log` theo byte-offset; đếm `activityCount` trong RAM; frontend giữ cursor offset | 1, 2, 3 |
| Ưu tiên 2 — Writer nhẹ & PostToolUse | Bỏ ghi đè `state.json` trong `Add-AiToolActivity`, endpoint `POST /api/ingest/activity`; ghi guard `verdict` + hook `PostToolUse` (`durationMs`, `status`); hiển thị trạng thái/thời lượng node trên UI | 4, 5, 6 |
| Ưu tiên 3 — Độ phủ đa AI | Ghi activity ở `Invoke-Git`, `Invoke-DbQuery`, `ask-ai`, `Invoke-AiWorker` + parser `stream-json` cho Claude; `TranscriptCollector` C# đọc nền transcript Codex/Claude/Antigravity | 7, 8 |
| Ưu tiên 4 — RunId & Vòng đời | Đăng ký worktree sạch Git (`_worktrees.json` + `<gitdir>/aikit-run.json`), sticky `sessionId → runId`, hỗ trợ Plan task; tách `_session-yyyy-MM-dd`, nhóm trên sidebar, xoay file > ngưỡng và dọn run cũ | 9, 10 |
| Tích hợp | Nối `Program.cs`, `DiffReader.cs`, `App.tsx`, `.claude/settings.json`; build và chạy đủ test mới + test hồi quy | 11 |

### Ngoài phạm vi

- Thay đổi cơ chế xác thực hoặc mở cổng ngoài `127.0.0.1` của `RunsReader` (giữ nguyên mô hình bảo mật của plan 081).
- Lưu nội dung file hoặc biến bí mật vào `activity.jsonl` (mọi `target`/`detail` vẫn đi qua `Hide-Secret` và cắt ngắn một dòng).
- Chuyển kho lưu trữ sang cơ sở dữ liệu quan hệ ngoài (vẫn giữ JSONL append-only làm nguồn sự thật trên đĩa để dễ kiểm tra và gỡ lỗi).

## 3. Hiện trạng (đọc từ code ngày 2026-12-07)

- **Đọc lại toàn bộ file ở mỗi thông báo SSE:** `ai/tools/runs-dashboard/server/RunsStore.cs:37-44` dùng `ReadToEnd()`, tách toàn bộ dòng và `JsonDocument.Parse` lại từ đầu mỗi lần `activity.jsonl` thêm một dòng. Với `live/*.log`, `RunsStore.cs:47,55` đọc hết file rồi cắt 60.000 ký tự cuối; khi log vượt 60 KB, `ai/tools/runs-dashboard/web/src/terminal/logDelta.ts:5-8` thấy `!next.startsWith(previous)` nên trả `reset: true`, làm `LogColumns.tsx:61-63` gọi `instance.reset()` gây nháy toàn cột terminal.
- **`ChangeStream` nhân bản watcher và có thể mất sự kiện cuối:** `ai/tools/runs-dashboard/server/ChangeStream.cs:16-31` tạo mới một `FileSystemWatcher` cho mỗi kết nối `/api/stream`, dùng bộ đệm mặc định 8 KB, không đăng ký `watcher.Error`, và chặn cứng mọi sự kiện đến trong vòng `250ms` sau lần phát trước (`now - last < 250ms` thì `return`). Nếu tác nhân ghi hai dòng cách nhau `100ms` rồi dừng hẳn, thông báo của dòng thứ hai bị bỏ qua.
- **Mỗi tool call đều khóa và ghi lại `state.json`:** `ai/tools/lib/RunState.ps1:248-260` trong `Add-AiToolActivity` phải lấy Named Mutex `Local\AiKitRunState-<runId>`, append `activity.jsonl`, rồi đọc `state.json`, tăng `activityCount`, ghi file `.tmp` và `File.Replace`. Một tool call vì thế sinh ra 2 lần ghi đĩa và 2 sự kiện `FileSystemWatcher` (`activity` + `state`).
- **Thiếu kết quả thực thi và verdict của guard:** `ai/hooks/pre-tool-hook.ps1:18-35,96-101` chạy `tool-activity` độc lập với kết quả của các guard và chỉ chạy ở `PreToolUse` (`.claude/settings.json:52-85`), nên `activity.jsonl` không biết lệnh có bị `git-guard`/`db-guard`/`build-guard` chặn không, chạy bao lâu hay lỗi với mã thoát nào.
- **Độ phủ chỉ giới hạn ở Claude hook và Codex worker:** các AI khác (`agy`, `copilot`, `cursor`, `opencode`, `vibe`) không kích hoạt `.claude/settings.json` nên thao tác qua `Invoke-Git.ps1`, `Invoke-DbQuery.ps1`, `ask-ai.ps1` hoặc phiên tương tác của chúng không lên sơ đồ node.
- **Định tuyến `runId` dễ rơi vào `_session`:** `ai/hooks/tool-activity-hook.ps1:40-57` chỉ khớp regex Jira key `wt-<Repo>/<key>` hoặc đối chiếu một bản ghi duy nhất trong `_active.json`. Task theo plan (`New-TaskWorktree.ps1 -Plan ...`), phiên đọc file chung (`ai/rules/...`), hoặc hai task chạy song song đều dễ bị đẩy về một thư mục `_session` duy nhất không bao giờ tự dọn; `Finish-Task.ps1:55` cũng chỉ cập nhật `RunState` khi `-Source jira`.

## 4. Thiết kế

```
ai/tools/runs-dashboard/
  schema/
    activity.schema.json          + callId, phase, verdict, status, durationMs, exitCode, source
  server/
    Contracts.cs                  DTO & IRunChangeNotifier dùng chung giữa các dịch vụ C#
    ChangeStream.cs               1 FileSystemWatcher singleton + trailing-edge coalescer + resync
    IncrementalTailReader.cs      đọc byte-offset an toàn theo ranh giới '\n' UTF-8
    RunsStore.cs                  hỗ trợ afterOffset/offset + đếm activityCount trong RAM
    IngestEndpoint.cs             POST /api/ingest/activity (tùy chọn push nhanh có token)
    TranscriptCollector.cs        đọc nền transcript Codex / Claude / Antigravity, khử trùng callId
    TranscriptParsers.cs          bộ parse từng định dạng transcript JSONL
    RunRetentionService.cs        xoay activity.jsonl lớn & dọn _session-* quá hạn
  web/src/
    api/ (client, hooks, stream)  quản lý con trỏ nextOffset & xử lý sự kiện resync
    graph/buildGraph.ts           ghép cặp start/end theo callId, tách badge blocked/error
    components/LogColumns.tsx     ghi thẳng chunk mới vào xterm.js theo byte-offset
    components/RunSidebar.tsx     tách nhóm Task Runs và Ad-hoc Sessions (_session*)

ai/hooks/
  pre-tool-hook.ps1               chạy guard trước, truyền verdict sang tool-activity
  tool-activity-hook.ps1          ghi phase=start (hoặc blocked) kèm callId
  post-tool-activity-hook.ps1     ghi phase=end kèm durationMs, status

ai/tools/
  lib/RunState.ps1                Add-AiToolActivity chỉ append JSONL (hoặc gọi ingest), bỏ sửa state.json
  lib/RunRouting.ps1              _worktrees.json + <gitdir>/aikit-run.json + sticky _sessions.json
  lib/AiActivityHelper.ps1        helper ghi log nhẹ cho gateway, tôn trọng AI_SKIP_ACTIVITY=1
  lib/ClaudeStreamEvents.ps1      parse stream-json cho worker họ Claude
  Prune-AiRuns.ps1                lệnh tay xoay/dọn thư mục runs có -DryRun
```

- **Đọc tăng dần theo byte-offset:** server chỉ đọc tới ký tự `\n` cuối cùng đã ghi hoàn chỉnh để không bao giờ parse nhầm dòng JSON đang ghi dở; `nextOffset` là vị trí byte ngay sau `\n` đó. Nếu `offset > fileLength` (do xoay hoặc tạo mới file), server trả `reset = true` để client xóa bộ đệm cũ và nạp đuôi mới.
- **Chống vòng lặp log từ chính Dashboard:** khi `DiffReader.cs` gọi `ai/tools/git/Invoke-Git.ps1` để phục vụ tab Diff, nó đặt `AI_SKIP_ACTIVITY=1`; `AiActivityHelper.ps1` thoát ngay khi thấy biến này.
- **Khử trùng lặp đa nguồn:** mỗi thao tác có thể đi qua hook (`source = "hook"`), gateway (`source = "gateway"`), hoặc bộ đọc transcript (`source = "transcript"`). `TranscriptCollector` giữ tập `callId` gần nhất theo run để bỏ qua thao tác đã được hook ghi; trong phiên Claude đã bật hook, `PreToolUse` gắn biến môi trường đánh dấu cho tiến trình con hoặc gộp theo `callId`.
- **Định tuyến sạch Git tuyệt đối:** thông tin gắn worktree với `runId` được ghi ở `<runs-root>/_worktrees.json` và `<gitdir>/aikit-run.json` (bên trong `.git/worktrees/<slug>/`), không tạo bất kỳ file nào trong cây thư mục làm việc của repo dự án.

## 5. Phase

Quy ước: các phase trong cùng **Wave 1** có tập file tạo/sửa **rời nhau 100%**, được thiết kế để giao cho **10 worker chạy đồng thời** ngay sau khi Phase 0 hoàn tất.

| Wave | Phase | Nhóm ưu tiên | Phụ thuộc |
|---|---|---|---|
| Wave 0 (khóa hợp đồng) | 0 | Nền tảng schema & kiểu dùng chung | không |
| Wave 1 (10 phase song song đồng thời) | 1, 2, 3 | Ưu tiên 1 — Streaming & Byte-offset | 0 |
| Wave 1 (cùng lượt trên) | 4, 5, 6 | Ưu tiên 2 — Writer nhẹ, PostToolUse & UI Node | 0 |
| Wave 1 (cùng lượt trên) | 7, 8 | Ưu tiên 3 — Độ phủ đa AI | 0 |
| Wave 1 (cùng lượt trên) | 9, 10 | Ưu tiên 4 — Định tuyến RunId & Vòng đời | 0 |
| Wave 2 (ghép nối & nghiệm thu) | 11 | Đấu nối entrypoint, build & full regression | 1–10 |

### Phase 0 — Khóa hợp đồng dữ liệu và kiểu dùng chung (độ phức tạp 2)

- **File:** `ai/tools/runs-dashboard/schema/activity.schema.json`, `ai/tools/runs-dashboard/web/src/api/types.ts`, `ai/tools/runs-dashboard/web/src/types/generated.ts`, `ai/tools/runs-dashboard/server/Contracts.cs` (mới).
- Mở rộng `activity.schema.json` với các trường tùy chọn `callId`, `phase` (`start | end | single`), `verdict` (`allowed | blocked | null`), `status` (`running | ok | error | blocked`), `durationMs`, `exitCode`, `source` (`hook | gateway | stream | transcript | ingest`); mọi bản ghi cũ không có các trường này vẫn hợp lệ.
- Chạy `npm run gen:types` để cập nhật `generated.ts`; bổ sung kiểu phản hồi có `nextOffset` và `reset` trong `types.ts`; tạo `Contracts.cs` chứa record DTO và interface `IRunChangeNotifier` cho phía C#.
- **Kiểm chứng:** `npm run typecheck` trong `web/` và `dotnet build` trong `server/` đều đạt 0 lỗi trước khi mở Wave 1.

### Phase 1 — Singleton `ChangeStream` và trailing-edge coalescer (độ phức tạp 2)

- **File:** `ai/tools/runs-dashboard/server/ChangeStream.cs`, `ai/tools/runs-dashboard/tests/Test-ChangeStream.ps1` (mới).
- Giữ một `FileSystemWatcher` duy nhất cho `RunsRoot` (`InternalBufferSize = 65536`), phát thông báo ra danh sách subscriber `Channel` của từng kết nối SSE; cài đặt `IRunChangeNotifier` để `IngestEndpoint` cũng phát sự kiện tức thì không cần chờ đĩa.
- Đổi cơ chế chống dội từ bỏ qua đầu kỳ sang **trailing-edge coalescer** (`150ms`): gộp nhiều lần ghi sát nhau nhưng luôn phát thông báo sau lần ghi cuối cùng. Xử lý `watcher.Error` bằng cách dựng lại watcher và gửi `event: resync`.
- **Kiểm chứng:** `pwsh -NoProfile -File ai/tools/runs-dashboard/tests/Test-ChangeStream.ps1`: 3 client SSE nối cùng lúc, ghi 2 dòng cách nhau `50ms` rồi dừng → cả 3 đều nhận thông báo cuối trong vòng `500ms`; giả lập tràn/khởi tạo lại phát đúng `event: resync`.

### Phase 2 — Đọc tăng dần theo byte-offset và đếm `activityCount` trong RAM (độ phức tạp 3)

- **File:** `ai/tools/runs-dashboard/server/RunsStore.cs`, `ai/tools/runs-dashboard/server/IncrementalTailReader.cs` (mới), `ai/tools/runs-dashboard/tests/Test-IncrementalStore.ps1` (mới).
- Viết `IncrementalTailReader.cs` đọc từ vị trí `afterOffset` bằng `FileStream.Seek`, dừng ở ký tự `\n` cuối cùng để bỏ qua dòng đang ghi dở, trả về `{ items, nextOffset, reset, hasMore }`. Hỗ trợ tương tự cho `Live(id, file, offset, tailChars)` trả chunk UTF-8 mới.
- Duy trì bộ nhớ đệm nhẹ theo `runId` trong `RunsStore.cs` để tính `activityCount` và `lastActivity` trực tiếp từ `activity.jsonl` (chỉ đọc phần byte tăng thêm khi file lớn lên; rơi về giá trị trong `state.json` nếu chưa có `activity.jsonl`).
- **Kiểm chứng:** `pwsh -NoProfile -File ai/tools/runs-dashboard/tests/Test-IncrementalStore.ps1`: kiểm tra file 5.000 dòng JSONL, dòng cuối chưa có `\n`, file `live/*.log` dài `120 KB`, và ca file bị cắt ngắn (`offset > length` trả `reset = true`).

### Phase 3 — Frontend cursor streaming và xóa nháy `xterm.js` (độ phức tạp 2)

- **File:** `ai/tools/runs-dashboard/web/src/api/client.ts`, `ai/tools/runs-dashboard/web/src/api/hooks.ts`, `ai/tools/runs-dashboard/web/src/api/stream.ts`, `ai/tools/runs-dashboard/web/src/components/LogColumns.tsx`, `ai/tools/runs-dashboard/web/src/terminal/logDelta.ts`, `ai/tools/runs-dashboard/web/src/terminal/logDelta.test.ts`.
- Lưu `nextOffset` cho `activity`, `events` và từng cột `live/*.log`; mỗi lần nhận SSE `change` chỉ tải phần byte mới rồi nối thêm vào danh sách hiện có (giữ trần bộ nhớ trên trình duyệt).
- Trong `LogColumns.tsx`: ghi thẳng phần chunk mới vào `xterm.js`, chỉ gọi `instance.reset()` khi `reset === true` hoặc đổi `runId`. Khi `stream.ts` nhận `event: resync`, đặt lại các offset về `null` để đồng bộ lại toàn phần.
- **Kiểm chứng:** `npx vitest run src/terminal/logDelta.test.ts` và `npm run typecheck` trong `ai/tools/runs-dashboard/web/` đều xanh.

### Phase 4 — `Add-AiToolActivity` không khóa `state.json` và HTTP Ingest API (độ phức tạp 2)

- **File:** `ai/tools/lib/RunState.ps1`, `ai/tools/runs-dashboard/server/IngestEndpoint.cs` (mới), `ai/tools/tests/Test-RunState.ps1`.
- Mở rộng `Add-AiToolActivity` nhận các trường mới của Phase 0 và bỏ hoàn toàn thao tác đọc/ghi `state.json` khỏi đường đi của từng tool call (Named Mutex chỉ còn bảo vệ `Update-AiRunState`).
- Khi có `AI_RUNS_INGEST_URL`, thử gửi nhanh qua HTTP tới `IngestEndpoint.cs` (`POST /api/ingest/activity`, timeout `150ms`), nếu lỗi hoặc chưa chạy reader thì tự động ghi thẳng vào `activity.jsonl` bằng `Append-JsonlLine`.
- **Kiểm chứng:** `pwsh -NoProfile -File ai/tools/tests/Test-RunState.ps1` trên cả PowerShell 7 và Windows PowerShell 5.1: 20 tiến trình song song ghi đủ 20 dòng hợp lệ mà không chạm `state.json`.

### Phase 5 — Hook `PreToolUse` có guard verdict và hook `PostToolUse` đo thời lượng (độ phức tạp 2)

- **File:** `ai/hooks/pre-tool-hook.ps1`, `ai/hooks/tool-activity-hook.ps1`, `ai/hooks/post-tool-activity-hook.ps1` (mới), `ai/tools/tests/Test-ToolActivityHook.ps1`.
- Trong `pre-tool-hook.ps1`: chạy toàn bộ guard trước rồi mới gọi `tool-activity` với kết quả tổng hợp (`verdict = "blocked"` kèm tên guard nếu `ExitCode -eq 2`, ngược lại `"allowed"`).
- Nếu bị chặn, ghi ngay một dòng `phase = "single"`, `status = "blocked"`. Nếu được phép, ghi `phase = "start"`, `status = "running"` với `callId` (`tool_use_id`) và lưu mốc thời gian bắt đầu vào `%TEMP%\aikit-calls` (tự dọn mục quá 1 giờ). `post-tool-activity-hook.ps1` đọc kết quả trả về để ghi `phase = "end"`, `durationMs`, `status` (`ok | error`).
- **Kiểm chứng:** `pwsh -NoProfile -File ai/tools/tests/Test-ToolActivityHook.ps1` và `Test-PreToolHook.ps1`: đủ ca lệnh thường (`start` + `end` có `durationMs`), ca bị guard chặn (`blocked`), và ca JSON hỏng (không bao giờ làm gãy tool call).

### Phase 6 — Sơ đồ node hiển thị trạng thái, thời lượng và bộ lọc lỗi/chặn (độ phức tạp 2)

- **File:** `ai/tools/runs-dashboard/web/src/graph/buildGraph.ts`, `ai/tools/runs-dashboard/web/src/graph/buildGraph.test.ts`, `ai/tools/runs-dashboard/web/src/components/GraphView.tsx`, `ai/tools/runs-dashboard/web/src/components/RightPanel.tsx`, `ai/tools/runs-dashboard/web/src/styles.css`.
- Ghép cặp bản ghi `start`/`end` theo `callId` trong `buildGraph.ts`; cộng tổng `durationMs`; không gộp chìm các thao tác có `status === 'error'` hoặc `verdict === 'blocked'` vào node thành công để người dùng nhìn thấy ngay trên làn của agent.
- Bổ sung kiểu hiển thị cho trạng thái `running`, `blocked`, `error`, nút lọc nhanh lỗi/bị chặn trên `GraphView.tsx`, và các trường `verdict`, `status`, `durationMs`, `source` trong tab Detail của `RightPanel.tsx`.
- **Kiểm chứng:** `npx vitest run src/graph/buildGraph.test.ts` đạt cho cả fixture cũ lẫn dữ liệu cặp `start`/`end`, `blocked`, `error`.

### Phase 7 — Ghi log tại các gateway dùng chung và stream parser cho Claude CLI (độ phức tạp 3)

- **File:** `ai/tools/lib/AiActivityHelper.ps1` (mới), `ai/tools/lib/ClaudeStreamEvents.ps1` (mới), `ai/tools/git/Invoke-Git.ps1`, `ai/tools/db/Invoke-DbQuery.ps1`, `ai/tools/ask-ai.ps1`, `ai/tools/Invoke-AiWorker.ps1`, `ai/tools/tests/Test-GatewayActivity.ps1` (mới).
- Gắn `AiActivityHelper.ps1` (fail-open, không in ra stdout làm hỏng phong bì JSON của caller) vào 4 cửa ngõ dùng chung để mọi thao tác Git, truy vấn DB, gọi chéo AI và chạy worker của `agy`, `copilot`, `cursor`, `opencode`, `vibe`, `codex` đều tự động được ghi kèm `durationMs` và trạng thái duyệt/từ chối.

> [!warning] Cảnh báo
> `AiActivityHelper.ps1` phải thoát ngay khi thấy `AI_SKIP_ACTIVITY=1` (dùng cho `DiffReader.cs` của dashboard và cho chính lệnh git bên trong hook/test), tránh tạo vòng lặp vô tận `DiffReader → Invoke-Git → activity.jsonl → SSE → DiffReader`.

- Viết `ClaudeStreamEvents.ps1` parse sự kiện `tool_use`/`tool_result` khi worker họ Claude chạy với luồng JSON để tạo node thao tác tương đương `CodexEvents.ps1`.
- **Kiểm chứng:** `pwsh -NoProfile -File ai/tools/tests/Test-GatewayActivity.ps1`: gọi qua `AI_CALLER=agy` sinh đúng bản ghi `source = "gateway"`; `AI_SKIP_ACTIVITY=1` không sinh bản ghi; output JSON của `ask-ai.ps1` và `Invoke-AiWorker.ps1` không đổi.

### Phase 8 — `TranscriptCollector` C# đọc nền transcript của các AI (độ phức tạp 3)

- **File:** `ai/tools/runs-dashboard/server/TranscriptCollector.cs` (mới), `ai/tools/runs-dashboard/server/TranscriptParsers.cs` (mới), `ai/tools/runs-dashboard/tests/Test-TranscriptCollector.ps1` (mới).
- Cài đặt `BackgroundService` tùy chọn theo dõi tăng dần (lưu vị trí đọc tại `<runs-root>/_collector_offsets.json`) các file transcript cục bộ của Codex (`~/.codex/sessions`), Claude (`~/.claude/projects`) và Antigravity (`~/.gemini/antigravity/brain/*/.system_generated/logs/transcript.jsonl`), hoặc danh sách thư mục trong `AI_TRANSCRIPT_DIRS`.
- Che bí mật, chuẩn hóa tên công cụ sang `read | search | write | shell | invoke`, gắn `source = "transcript"`, và khử trùng lặp theo `callId` nếu thao tác đã có trong run.
- **Kiểm chứng:** `pwsh -NoProfile -File ai/tools/runs-dashboard/tests/Test-TranscriptCollector.ps1` với mẫu transcript của cả 3 họ AI → ghi đúng vào `activity.jsonl`, khởi động lại collector không đọc trùng phần cũ, trùng `callId` không bị nhân đôi.

### Phase 9 — Định tuyến `runId` sạch Git và sticky `sessionId → runId` (độ phức tạp 2)

- **File:** `ai/tools/lib/RunRouting.ps1` (mới), `ai/tools/New-TaskWorktree.ps1`, `ai/tools/Start-JiraTask.ps1`, `ai/tools/Finish-Task.ps1`, `ai/tools/tests/Test-RunRouting.ps1` (mới).
- Khi tạo worktree cho Jira hoặc Plan (`New-TaskWorktree.ps1`, `Start-JiraTask.ps1`), đăng ký ánh xạ đường dẫn worktree → `{ runId, key, source, repo, branch }` vào `<runs-root>/_worktrees.json` và ghi `<gitdir>/aikit-run.json` bên trong `.git/worktrees/<slug>/`. Cập nhật `Finish-Task.ps1` ghi trạng thái kết thúc cho cả `-Source plan` lẫn `-Source jira`.

> [!warning] Cảnh báo
> Không tạo file đánh dấu bên trong thư mục làm việc của worktree dự án (`worktree/wt-<Repo>/<slug>`), vì file lạ chưa được ignore sẽ làm bẩn `git status --short` và chặn `Deliver-JiraTask.ps1`.

- Duy trì bảng sticky `<runs-root>/_sessions.json` (`sessionId → { runId, updatedAt }`, hết hạn sau 6 giờ) để khi một phiên đã làm việc trong worktree của task, các thao tác đọc file chung ngoài worktree vẫn vào đúng `runId` đó kể cả khi chạy nhiều task song song. Lệnh không thuộc task nào được đưa vào `_session-yyyy-MM-dd` (UTC).
- **Kiểm chứng:** `pwsh -NoProfile -File ai/tools/tests/Test-RunRouting.ps1`: hai phiên song song (1 Jira + 1 Plan) cùng đọc `ai/rules/workspace-conventions.md` vẫn tách đúng về hai run riêng; `git status --short` trong worktree hoàn toàn rỗng.

### Phase 10 — Nhóm `_session` trên giao diện, xoay file lớn và dọn run cũ (độ phức tạp 2)

- **File:** `ai/tools/runs-dashboard/server/RunRetentionService.cs` (mới), `ai/tools/Prune-AiRuns.ps1` (mới), `ai/tools/runs-dashboard/web/src/components/RunSidebar.tsx`, `ai/tools/tests/Test-RunRetention.ps1` (mới).
- Trong `RunSidebar.tsx`: tách danh sách thành nhóm **Task Runs** (Jira / Plan) ở trên và mục thu gọn **Sessions** (`_session*`) ở dưới.
- Trong `RunRetentionService.cs` và `Prune-AiRuns.ps1 [-Days 14] [-MaxActivityMb 10] [-DryRun]`: khi `activity.jsonl` vượt ngưỡng dung lượng, nén phần cũ sang `activity.<ts>.jsonl.gz` và giữ lại 500 dòng cuối trong `activity.jsonl`; tự dọn các thư mục `_session-*` không cập nhật quá số ngày quy định (không bao giờ xóa task run đang `running` hoặc `needsDecision.required = true`).

> [!question] Câu hỏi mở
> Ngưỡng mặc định xoay `activity.jsonl` ở **10 MB** và dọn `_session-*` sau **14 ngày** đã đúng ý người dùng chưa, hay cần giữ lâu hơn?

- **Kiểm chứng:** `pwsh -NoProfile -File ai/tools/tests/Test-RunRetention.ps1`: kiểm tra xoay file giữ 500 dòng đuôi, bảo toàn run đang chạy, và chế độ `-DryRun` không xóa file.

### Phase 11 — Đấu nối entrypoint, build và nghiệm thu tổng thể (độ phức tạp 2)

- **File:** `ai/tools/runs-dashboard/server/Program.cs`, `ai/tools/runs-dashboard/server/ReaderOptions.cs`, `ai/tools/runs-dashboard/server/DiffReader.cs`, `ai/tools/runs-dashboard/web/src/app/App.tsx`, `.claude/settings.json`, kèm đấu gọi `RunRouting.ps1` trong `ai/hooks/tool-activity-hook.ps1` và `ai/tools/lib/AiActivityHelper.ps1`.
- Nối các tham số `afterOffset`/`offset` vào route của `Program.cs`; đăng ký Singleton `ChangeStream`, `IngestEndpoint`, `TranscriptCollector`, `RunRetentionService`; đặt `AI_SKIP_ACTIVITY=1` trong `DiffReader.cs`; nối `resync` trong `App.tsx`; thêm `post-tool-activity-hook.ps1` vào `PostToolUse` của `.claude/settings.json`.
- Chạy `ai/tools/runs-dashboard/scripts/Build-RunsDashboard.ps1` để đóng gói bản `web/dist` và `RunsReader` mới.
- **Kiểm chứng:** chạy toàn bộ 10 file test mới của Phase 1–10 cộng với bộ hồi quy `Test-RunsReader.ps1`, `Test-RunsReaderPty.ps1`, `Test-PreToolHook.ps1`, `Test-DocReadGuard.ps1`, `Test-KitPortability.ps1` và `npx vitest run` — tất cả đều xanh.

## 6. Tiêu chí hoàn thành

- [ ] `ChangeStream` dùng một `FileSystemWatcher` duy nhất, không làm rơi thông báo của dòng ghi cuối trong cửa sổ debounce và tự phát `resync` khi lỗi buffer (`Test-ChangeStream.ps1`).
- [ ] `activity.jsonl`, `events.jsonl` và `live/*.log` đều đọc tăng dần theo byte-offset; cột log `xterm.js` không còn bị reset khi vượt 60 KB (`Test-IncrementalStore.ps1`, `logDelta.test.ts`).
- [ ] `Add-AiToolActivity` không còn đọc/ghi `state.json` ở mỗi tool call, nhưng API vẫn trả đúng `activityCount` và `lastActivity` (`Test-RunState.ps1`, `Test-IncrementalStore.ps1`).
- [ ] Tool call đi qua Claude có đủ `verdict` của guard và `durationMs`/`status` từ `PostToolUse`; sơ đồ hiển thị tách biệt thao tác lỗi hoặc bị chặn (`Test-ToolActivityHook.ps1`, `buildGraph.test.ts`).
- [ ] Thao tác qua `Invoke-Git.ps1`, `Invoke-DbQuery.ps1`, `ask-ai.ps1`, `Invoke-AiWorker.ps1` của AI ngoài Claude hiện lên `activity.jsonl`, và việc mở tab Diff trên dashboard không tự sinh log vòng lặp (`Test-GatewayActivity.ps1`).
- [ ] `TranscriptCollector` đọc được mẫu transcript của Codex, Claude và Antigravity mà không nhân đôi bản ghi trùng `callId` (`Test-TranscriptCollector.ps1`).
- [ ] Cả Jira task lẫn Plan task chạy song song đều định tuyến đúng `runId` (kể cả khi đọc file chung qua sticky `sessionId`), không tạo file lạ trong working tree của worktree (`Test-RunRouting.ps1`).
- [ ] `_session` tách theo ngày, gom nhóm gọn trên sidebar, có cơ chế tự xoay file lớn và `Prune-AiRuns.ps1` hỗ trợ `-DryRun` (`Test-RunRetention.ps1`).
- [ ] `Build-RunsDashboard.ps1` và toàn bộ test hồi quy sẵn có của workspace đạt 100%.

> [!warning] Chưa kiểm chứng
> - **Đã kiểm:** đọc mã nguồn đối chiếu hợp đồng toàn bộ 48 file tạo/sửa qua Phase 0–11; kiểm tra cú pháp AST PowerShell trên toàn bộ 22 file `.ps1` (0 lỗi); quét tĩnh tính khả chuyển của `ai/` theo `ai/kit.json`; gỡ sạch cả 10 worktree và nhánh tạm bằng `Remove-TaskWorktree.ps1`.
> - **Chưa kiểm:** chưa chạy `Build-RunsDashboard.ps1`, `npx vitest run`, và các script test (`Test-ChangeStream.ps1`, `Test-IncrementalStore.ps1`, `Test-RunState.ps1`, `Test-ToolActivityHook.ps1`, `Test-GatewayActivity.ps1`, `Test-TranscriptCollector.ps1`, `Test-RunRouting.ps1`, `Test-RunRetention.ps1`, `Test-RunsReader.ps1`, `Test-PreToolHook.ps1`) do tuân thủ `ai/rules/build-test.md` (chỉ chạy khi người dùng yêu cầu rõ).

## 7. Rủi ro

| Rủi ro | Mức | Giảm thiểu |
|---|---|---|
| `DiffReader.cs` gọi `Invoke-Git.ps1` sinh thêm dòng `activity.jsonl`, kích hoạt SSE gọi lại diff vô tận | Cao | Truyền `AI_SKIP_ACTIVITY=1` từ `DiffReader.cs` và kiểm tra đầu tiên trong `AiActivityHelper.ps1`; có test riêng ở Phase 7 |
| File định tuyến đặt nhầm trong thư mục làm việc của worktree làm bẩn `git status` của repo `src/` | Cao | Chỉ lưu tại `<runs-root>/_worktrees.json` và `<gitdir>/aikit-run.json` bên trong `.git/worktrees/`; kiểm tra `git status --short` rỗng trong `Test-RunRouting.ps1` |
| Dòng JSONL đang được ghi dở đúng thời điểm reader đọc theo byte-offset | Trung bình | `IncrementalTailReader.cs` chỉ đọc đến ký tự `\n` hoàn chỉnh cuối cùng, phần lẻ để lại cho lần đọc kế tiếp |
| Một lệnh trong phiên Claude bị ghi hai lần (vừa bởi `PreToolUse`, vừa bởi gateway hoặc `TranscriptCollector`) | Trung bình | Khử trùng lặp theo `callId` ở `TranscriptCollector`; đánh dấu biến môi trường từ hook xuống tiến trình con để gateway không ghi đúp |
| Định dạng transcript nội bộ của các AI CLI thay đổi theo phiên bản | Thấp | Mỗi parser bọc `try/catch` độc lập theo từng dòng, lỗi parse bỏ qua êm và vẫn còn lớp log từ gateway + hook |
| Xoay file `activity.jsonl` làm lệch `offset` mà trình duyệt đang giữ | Thấp | Khi `offset > fileLength`, reader trả `reset = true` để trình duyệt nạp lại phần đuôi mới |

## 8. Diagram

Chưa vẽ (vẽ sau theo yêu cầu).

## 9. Nhật ký thay đổi

- 2026-12-07: tạo plan (draft) bao phủ 4 mức ưu tiên cải thiện ghi/lấy log cho Runs Dashboard, tách thành Phase 0 (khóa hợp đồng), Phase 1–10 (10 track độc lập file chạy đồng thời ở Wave 1) và Phase 11 (đấu nối & nghiệm thu ở Wave 2).
- 2026-12-07: người dùng duyệt triển khai với tổ hợp 4 họ AI CLI (`vibe`, `codex`, `claude haiku`, `agy gemini-4-hydrogen`); hoàn tất Phase 0 (khóa hợp đồng schema/TS/C#) và mở Wave 1 cho 10 worker.
- 2026-12-07: hoàn tất Wave 1 (10 worker chạy song song trên 10 worktree riêng: `p01`, `p04`, `p09` bằng `agy gemini-4-hydrogen` đạt sau 105–144s; `p02`, `p07`, `p08` bằng `codex`/`codex-agent`/`codex-work` đạt sau 153–566s; `p03`, `p05`, `p06` bằng `claude haiku` đạt sau 153–246s; `p10` trên `vibe` dừng ở `token_limit`, thử `agy` bị chặn quyền shell ở chế độ headless, chuyển sang `claude haiku` đạt sau 244s) và hoàn tất Phase 11 (đấu nối `Program.cs`, `DiffReader.cs`, `App.tsx`, `refetch.ts`, `tool-activity-hook.ps1`, `.claude/settings.json`, `ai/kit.json`; sửa 5 điểm lệch giao diện giữa các worker). Đã kiểm tra bằng đọc mã nguồn; chưa chạy build/test.
