# Runbook deploy hybrid trên máy Windows server

Ghi lại lần deploy thực tế ngày 2026-11-01 (revision `e84aff4`, Windows 11 Pro, Docker Desktop 4.97.0). Làm theo thứ tự; mỗi bước có lệnh kiểm tra. Đây là đường **hybrid**: Postgres/Redis/RabbitMQ chạy trong Docker, API và Worker chạy trực tiếp bằng `dotnet` qua `scripts/run-local.ps1`. `deploy/deploy.ps1` chỉ dành cho VM Linux, không dùng trên máy này.

## Chạy nhanh bằng script

Sau khi đã làm mục 0–3 một lần (Docker, `.env.local`, migration), từ gốc repo:

```powershell
pwsh -File deploy/windows-server/start.ps1   # mở Docker Desktop nếu cần, lên hạ tầng, chạy API + Worker nền, chờ health
pwsh -File deploy/windows-server/stop.ps1    # dừng API + Worker và hạ tầng, GIỮ dữ liệu
```

Thêm `-Migrate` cho `start.ps1` khi có migration mới. PID launcher lưu ở `%TEMP%\hrm-run-local.pid`, log ở `%TEMP%\hrm-run-local.log`.

## 0. Điều kiện một lần (chỉ khi máy chưa có)

1. Cài Docker Desktop (cần quyền admin, sẽ có hộp UAC):

   ```powershell
   winget install --id Docker.DockerDesktop -e --accept-package-agreements --accept-source-agreements --silent
   ```

2. Cài WSL, chạy PowerShell **với quyền admin** (không cần cài bản Linux):

   ```powershell
   wsl --install --no-distribution
   ```

3. **Khởi động lại máy.** Sau đó mở Docker Desktop một lần, chấp nhận điều khoản, chờ engine chạy.
4. Docker CLI nằm ở `C:\Program Files\Docker\Docker\resources\bin`; nếu terminal chưa nhận lệnh `docker` thì thêm vào PATH của phiên:

   ```powershell
   $env:Path += ";C:\Program Files\Docker\Docker\resources\bin"
   docker version --format '{{.Server.Version}}'
   ```

Cần sẵn .NET SDK (máy này: 10.0.x) và PowerShell 7 (`pwsh`).

## 1. Tạo `.env.local` (một lần)

Mẫu đầy đủ: [local.env.example](local.env.example) (copy ra gốc repo thành `.env.local` rồi điền các `<...>`). `.env.local` đã nằm trong `.gitignore`; không commit. Nếu file đã tồn tại thì **không ghi đè**, chỉ thêm biến thiếu. Nội dung khung theo [02-configuration](../../documentation/getting-started/02-configuration.md). Các giá trị sinh ngẫu nhiên lần này:

- `POSTGRES_PASSWORD` và mật khẩu trong `CONNECTIONSTRINGS__DEFAULT`: 24 ký tự hex (không dùng `;` hay dấu nháy vì launcher không parse quote).
- `RABBIT__PASS`: 24 ký tự hex.
- `Notifications__SecretKey`: base64 của 32 byte ngẫu nhiên.
- Ba API key (`local-creator`, `local-approver`, `local-ops`): mỗi key là 32 byte hex ngẫu nhiên; `.env.local` chỉ lưu **SHA-256 hash** (`Auth__ApiKeys__N__KeyHash`) cùng scope. Raw key lưu ở `%USERPROFILE%\.hrm\keys.txt` (ngoài repo). Client gửi header `X-Api-Key`.

Hai biến **cần điền thủ công** (hiện là placeholder):

| Biến | Cần |
|---|---|
| `OPENAI_API_KEY` | key thật của provider cho Planner |
| `AI__MODEL`, `AiConnections__planner__Model` | model ID mà tài khoản có quyền |

Đổi provider Planner (gemini, anthropic, CLI…) thì sửa `AiConnections__planner__*` theo [release-deployment](../../documentation/operations/release-deployment.md#planner-bắt-buộc-plan-041). Thiếu key Planner thì Worker khởi động được nhưng job dùng Planner sẽ lỗi.

## 2. Hạ tầng Docker

```powershell
docker compose --env-file .env.local config --quiet
docker compose --env-file .env.local up -d postgres redis rabbitmq
```

Lần đầu kéo image `postgres:16`, `redis:7`, `rabbitmq:3-management` (vài trăm MB). Kiểm tra:

```powershell
docker compose --env-file .env.local exec -T postgres sh -c 'pg_isready -U "$POSTGRES_USER" -d "$POSTGRES_DB"'
docker compose --env-file .env.local exec -T redis redis-cli ping
docker compose --env-file .env.local exec -T rabbitmq rabbitmq-diagnostics -q ping
```

Kỳ vọng: `accepting connections`, `PONG`, `Ping succeeded`. Không dùng `docker compose down -v`: lệnh này xoá volume dữ liệu.

## 3. Migration

```powershell
dotnet tool restore
pwsh -File scripts/run-local.ps1 -EnvFile .env.local -Migrate
```

Kỳ vọng dòng cuối `Done.`. Lần chạy hai là no-op. Với DB đã có dữ liệu, backup trước ([backup-restore](../../documentation/operations/backup-restore.md)). Migration không tạo app role hạn chế hay áp RLS; xem [multi-tenancy](../../documentation/architecture/multi-tenancy.md) và [Haff runbook](../../documentation/integrations/rocket-chat-supporter.md) khi cần.

## 4. Chạy API và Worker (nền)

```powershell
$log = "$env:TEMP\hrm-run-local.log"
Start-Process pwsh -ArgumentList '-NoProfile','-File','scripts/run-local.ps1','-EnvFile','.env.local' `
  -WindowStyle Hidden -PassThru -RedirectStandardOutput $log -RedirectStandardError "$log.err"
```

Script build rồi chạy API (cổng 8080) và Worker (health cổng 9465). Chờ khoảng 1 phút. Ghi lại PID trả về để dừng sau.

## 5. Kiểm tra

```powershell
Invoke-RestMethod http://localhost:8080/health/ready
Invoke-RestMethod http://localhost:9465/health
$k = ((Get-Content "$env:USERPROFILE\.hrm\keys.txt" | ? { $_ -like 'creator=*' }) -replace 'creator=','')
Invoke-WebRequest http://localhost:8080/api/projects -UseBasicParsing                              # kỳ vọng 401
Invoke-WebRequest http://localhost:8080/api/projects -Headers @{'X-Api-Key'=$k} -UseBasicParsing  # kỳ vọng 200
```

Kết quả lần deploy này:

- `postgres`, `rabbitmq`, `redis`: Healthy; `worker`: `consuming`.
- `/health/ready` tổng thể **Degraded**, bình thường ở cấu hình này: `laya unreachable` (chưa có server Laya), `qdrant` là `not configured`, và các CLI `aider`, `amazon-q`, `claude`, `codex`, `gemini`, `llm` chưa cài trên máy (chỉ `ollama` có).
- Không có API key → 401; có key → 200.
- Cảnh báo `Failed to determine the https port for redirect` là vô hại với HTTP local.

Health không chứng minh Worker nhận job được. Muốn chạy job thật cần: key và model hợp lệ cho Planner, ít nhất một AI CLI cài và đăng nhập, sandbox ([sandbox](../../documentation/security/sandbox.md)).

## 6. Dừng và chạy lại

Dừng API/Worker (cả cây tiến trình, thay `<PID>` bằng PID của `pwsh` ở bước 4):

```powershell
taskkill /T /F /PID <PID>
```

Dừng hạ tầng mà **giữ dữ liệu**:

```powershell
docker compose --env-file .env.local stop
```

Lần sau chỉ cần: mở Docker Desktop → `docker compose --env-file .env.local up -d postgres redis rabbitmq` → bước 3 nếu có migration mới → bước 4 → bước 5.

## 7. Cấu hình để job chạy thật bằng Claude (đã làm, đã chạy được)

Thêm các dòng sau vào `.env.local`, rồi restart API/Worker:

```
CLAUDE_CODE_OAUTH_TOKEN=<token từ `claude setup-token`, tự điền>
AI__PROVIDER=claude
AI__MODEL=claude-sonnet-5-5
AiConnections__planner__Kind=Cli
AiConnections__planner__Cli=claude
AiConnections__planner__Model=claude-sonnet-5-5
AiCli__Providers__claude__Executable=C:\Users\<user>\AppData\Roaming\npm\node_modules\@anthropic-ai\claude-code\bin\claude.exe
AiCli__Providers__claude__ExtraArgs__0=--permission-mode
AiCli__Providers__claude__ExtraArgs__1=acceptEdits
Workspace__AllowFileRepos=true
```

Lý do từng dòng, rút ra từ lỗi gặp thật:

| Dòng | Lý do |
|---|---|
| `Planner Kind=Cli`, `Cli=claude` | Token OAuth chỉ dùng được với lệnh `claude`, không dùng cho Planner HTTP gọi API Anthropic. |
| `...claude__Executable=...claude.exe` | Worker chạy lệnh tên `claude` không có đuôi nên không thấy `claude.cmd` của npm (health báo `cli not available`). Trỏ thẳng tới `claude.exe`. |
| `ExtraArgs ... acceptEdits` | Chế độ headless mặc định từ chối ghi 4 file `.ai-run/`, run lỗi `MISSING_ARTIFACT`. `acceptEdits` cho sửa file trong workspace, vẫn chặn lệnh shell. Lưu ý: job `implement` cần chạy test (shell) sẽ bị từ chối; muốn mở thì dùng sandbox Docker. |
| `Workspace__AllowFileRepos=true` | Cho dùng repo `file:///...` để thử cục bộ; mặc định bị chặn (`RepoUrl scheme 'file' is not allowed`). Chỉ bật cho thử nghiệm local. |

Backend sandbox hiện là `JobObject`: chỉ giới hạn tài nguyên, **không** cô lập file hay mạng. Chỉ chạy repo tin cậy cho tới khi chuyển sang Docker.

### Tạo project, gửi và duyệt một request thử

Raw key nằm ở `%USERPROFILE%\.hrm\keys.txt` (`creator`, `approver`, `ops`). Header: `X-Api-Key`. Các endpoint dưới đều ở `http://localhost:8080`.

1. Tạo repo thử cục bộ (một lần), ví dụ `C:\Users\<user>\hrm-test-repo` với vài file, `git init -b main` và một commit.
2. Tạo project (key `creator`): `POST /api/projects` với `{ "name": "local-smoke", "repoUrl": "file:///C:/Users/<user>/hrm-test-repo", "defaultBranch": "main" }`. Lưu `id`.
3. Thêm key approver vào project, nếu không `GET .../approval` trả 404: `POST /api/projects/{id}/members` với `{ "subjectId": "local-approver", "role": "Maintainer" }` (key `creator`).
4. Xem trước không tốn token: `POST /api/work-requests` với `"dryRun": true`.
5. Gửi thật (key `creator`, thêm header `Idempotency-Key`): `POST /api/work-requests` với `title`, `description`, `mode: "analyze"` (chỉ đọc), `projectId`. Request chuyển `AwaitingApproval`.
6. Lấy hash: `GET /api/work-requests/{id}/approval` (key `approver`) → `snapshotHash`.
7. Duyệt: `POST /api/work-requests/{id}/approve` (key `approver`) với `{ "expectedHash": "<snapshotHash>", "reason": "..." }`.
8. Theo dõi: `GET /api/work-requests/{id}` đến khi `Completed`; kết quả ở `/result`; log từng run ở `/runs/{runId}/transcript`.

Kết quả lần thử (2026-11-01): Planner, triage và executor đều chạy bằng Claude, request `Completed`. Mỗi lần thử tốn khoảng vài cent USD.

## 8. Sandbox Docker (đã làm, đã chạy được)

Dựng ảnh runner từ gốc repo. Ghim Claude Code cùng phiên bản trên host (xem `claude --version`); bản cũ hơn không nhận model mới (`claude-haiku-5-5` báo `unrecognized_model`, triage lỗi rồi tự lùi về T2):

```powershell
docker build -f docker/ai-cli-runner/Dockerfile --build-arg CLAUDE_CODE_VERSION=2.1.316 -t hrm/ai-cli-runner:latest .
docker run --rm --entrypoint claude hrm/ai-cli-runner:latest --version
```

Trong `.env.local`:

- **Xoá** dòng `AiCli__Providers__claude__Executable=...`. Với Docker, preflight chạy `claude --version` *trong container* nên lệnh phải là `claude`, không phải đường dẫn Windows.
- Thêm:

```
Sandbox__Backend=Docker
Sandbox__AllowNoSandbox=false
Sandbox__Docker__Executable=C:\Program Files\Docker\Docker\resources\bin\docker.exe
```

Dòng `Executable` của docker cần vì Worker chạy ngầm có thể không có Docker trong PATH.

Restart API/Worker, rồi kiểm tra log có dòng `Sandbox backend "Docker"` kèm `FilesystemIsolation, NetworkIsolation, NetworkAllowlist, ...` và `AI CLI "claude" khả dụng ... [sandbox]`. Sau khi dựng lại ảnh, chờ khoảng 60 giây (cache kiểm tra khả dụng) rồi mới gửi request.

Kiểm tra dọn dẹp, kỳ vọng không có gì in ra sau khi run xong:

```powershell
docker ps -a --filter label=hrm.sandbox=1
docker network ls --filter label=hrm.sandbox=1
```

Đã thử (2026-11-01): request `analyze` đi qua sandbox Docker, `Completed`, không còn container hay mạng thừa. Chế độ `acceptEdits` vẫn bật; trong container có thể cân nhắc mở rộng quyền cho job `implement` (chạy test), chưa làm.

## Chưa làm trong lần này

Dashboard Angular (`web`), Qdrant, Laya, RLS/app role, Haff/Rocket.Chat, cài codex/gemini (cần key), tự khởi động khi boot, lịch backup, trần chi phí, quyền shell/test cho job `implement` trong sandbox. Bật từng nhóm theo [05-integrations](../../documentation/getting-started/05-integrations.md) và [04-feature-matrix](../../documentation/getting-started/04-feature-matrix.md).
