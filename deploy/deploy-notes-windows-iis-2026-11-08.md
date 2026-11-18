# Ghi chú deploy HRM lên máy Windows này (IIS) - 2026-11-08

File này tóm tắt: đã làm gì, để làm gì, làm như thế nào, trạng thái hiện tại và việc còn lại.
Chi tiết lệnh đã chạy theo thời gian nằm ở `deploy-log-2026-11-08.md` (cùng thư mục). File này không chứa giá trị secret.

## 1. Mục tiêu
Đưa hệ thống HRM (API + Worker chạy AI CLI) lên **chính máy Windows này** và để nó chạy lâu dài (máy này là máy chạy thật).

## 2. Hai hướng deploy và vì sao chọn hướng thứ hai

| | Quy trình chính thức (Docker Compose theo release) | Cài trực tiếp trên Windows + IIS (đã dùng) |
|---|---|---|
| Cách chạy | `deploy/deploy.sh` -> `deployment.py` trên VM Linux | Tự publish API/Worker, Docker chỉ cho DB/Redis/Rabbit |
| Điều kiện | Image GHCR theo digest từ GitHub Release `release.json` | Không cần release |
| Có sẵn | Backup + migrate + smoke + rollback tự động | Backup đêm (tự viết); không smoke/rollback tự động |
| Trạng thái | **Bị chặn** (xem mục 3) | Đang chạy |

Quy trình chính thức không dùng được vì: (a) chưa có release/image nào; (b) script từ chối Windows (cần Docker socket `unix://`).
Người dùng quyết định: máy này là máy chạy thật, không cần ra ngoài, bỏ qua gate release, dùng IIS.

## 3. Thử release trước (không thành công)
- Kiểm tra: không có GitHub Release, không có tag `v*`, CI Sandbox trên `main` (87006aa) đang đỏ, không có `evals/evidence/current.json`.
- Đã chạy: `git tag -a v0.1.0-rc1 -m 'Release v0.1.0-rc1' 87006aa` rồi `git push origin v0.1.0-rc1`.
- Kết quả: workflow Release (run 42456049503) fail ở job `validate`, gate evidence: không tìm thấy `evals/evidence/current.json`. Không có image nào được publish.
- Hệ quả: tag `v0.1.0-rc1` nằm trên remote và **không được dùng lại**. Bản release sau phải là `v0.1.0-rc2`.
- Live eval (để sinh evidence) cần API key provider trong GitHub secrets; repo chưa có nên không chạy được. Không tự tạo evidence giả.

## 4. Kiến trúc đã dựng trên máy này

```
Trình duyệt/tool  ->  IIS site HrmApi  127.0.0.1:8080   (API, .NET 8, app pool HrmApi)
                          |
                          +-> Postgres 16 (Docker)  127.0.0.1:5432
                          +-> Redis 7     (Docker)  127.0.0.1:6379
                          +-> RabbitMQ    (Docker)  127.0.0.1:5672
Task "HrmWorker" (khi phung đăng nhập) -> dotnet Hrm.Worker.dll (health 127.0.0.1:9465)
      Worker -> docker run image hrm/ai-cli-runner:latest (sandbox chạy AI CLI claude)
Task "HrmBackup" (02:00 mỗi ngày) -> pg_dump -Fc vào C:\hrm\backup
```
Vì sao Worker không nằm trong IIS: nó là tiến trình nền, phải gọi Docker để chạy sandbox; IIS chỉ phù hợp cho API web.
Vì sao Worker chạy theo task lúc đăng nhập (không phải Windows Service): Docker Desktop chạy theo phiên đăng nhập của user `phung`, service chạy tài khoản khác sẽ không truy cập được Docker.

## 5. Các bước đã làm và cách làm

1. **Đọc tài liệu và code**: `documentation/operations/release-deployment.md`, `deploy/*`, workflow `release.yml`, `eval-live.yml`, `sandbox.yml`.
2. **Cài IIS** (người dùng chạy trong terminal admin, vì phiên Claude không elevate được):
   `Enable-WindowsOptionalFeature -Online -FeatureName IIS-WebServer,IIS-ManagementConsole,IIS-ASPNET45 -All` và `winget install Microsoft.DotNet.HostingBundle.8`.
3. **Publish**: `dotnet publish src/Hrm.Api` và `src/Hrm.Worker` (`-c Release -p:Version=0.1.0-local`) ra `C:\Users\phung\hrm-deploy\api` và `\worker`.
4. **Hạ tầng bằng Docker**: `docker compose up -d --wait` trong `hrm-deploy\infra` (project `hrm-iis`), chỉ bind 127.0.0.1, mật khẩu Postgres/Rabbit sinh ngẫu nhiên, lưu ở `infra\.env`.
5. **Migration**: cài `dotnet-ef` vào thư mục riêng, sinh script idempotent (`dotnet-ef migrations script --idempotent`, 2700 dòng, 0 lệnh DROP), áp bằng `docker exec ... psql`. Kết quả: 33 migration trong `__EFMigrationsHistory`.
   (Lý do: `Database:AutoMigrate` bị từ chối ở môi trường Production.)
6. **Cấu hình**: sinh 4 API key (operator, smoke, approver, metrics) - key gốc ở `secrets.txt`, chỉ hash SHA-256 nằm trong `appsettings.Production.json`; sinh key mã hoá thông báo; Worker dùng planner CLI `claude`, model `claude-sonnet-5-5`, token `CLAUDE_CODE_OAUTH_TOKEN` lấy từ `.env.local` (lưu `worker.env`).
7. **Chạy thử API** bằng `dotnet Hrm.Api.dll` trên cổng tạm 18090 trước khi dựng IIS: `/api/version` đúng, Postgres/Redis/Rabbit Healthy.
8. **`install.ps1` (chạy bằng admin)**: tạo `C:\hrm\{api,worker,infra,secrets,workspaces,backup,logs}`, khoá ACL, tạo site IIS bằng `appcmd`, đăng ký hai scheduled task.
9. **Kiểm tra sau cài**: API qua IIS OK (`0.1.0-local`). Worker chưa chạy (xem mục 7).

## 6. Lỗi gặp phải và cách xử lý
| Lỗi | Nguyên nhân | Xử lý |
|---|---|---|
| Ghi `C:\inetpub` bị từ chối | Phiên Claude không phải admin | Publish ra thư mục profile, rồi copy bằng script admin |
| `install.ps1` báo "Run as Administrator" dù đã admin | Tôi gọi `IsInRole('Administrator')` sai tên nhóm | Dùng `[Security.Principal.WindowsBuiltInRole]::Administrator` |
| `icacls`: không ánh xạ được `IIS AppPool\HrmApi` | Cấp quyền trước khi tạo app pool | Chuyển cấp quyền xuống sau khi tạo/khởi động pool |
| `Test-Path IIS:\...` lỗi COM `0x80040154` | Thiếu feature IIS Management Scripting Tools (module WebAdministration) | Dùng `appcmd.exe` thay vì module |
| Task Worker lỗi `0x80070002` | Task gọi `pwsh.exe` (PowerShell 7 là app Store, không tìm thấy) | Đổi sang `powershell.exe` 5.1; `install.ps1` đã sửa; task đang chạy cần admin sửa tay |
| Backup bằng `>` làm hỏng file nhị phân | Chuyển hướng PowerShell mã hoá lại dữ liệu | Dump và `pg_restore --list` trong container rồi `docker cp` ra ngoài |

## 7. Trạng thái hiện tại
Đã chạy: IIS site `HrmApi` (127.0.0.1:8080), Postgres/Redis/Rabbit, 33 migration, 2 scheduled task đã đăng ký.
**Chưa chạy: Worker.** Task còn trỏ `pwsh.exe` nên lỗi. `/health/ready` đang Degraded (Worker, Laya, AI provider chưa lên).
Lệnh sửa (chạy trong terminal admin):
```powershell
$ps="$env:windir\System32\WindowsPowerShell\v1.0\powershell.exe"
Set-ScheduledTask HrmWorker -Action (New-ScheduledTaskAction -Execute $ps -Argument '-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File C:\hrm\run-worker.ps1')
Set-ScheduledTask HrmBackup -Action (New-ScheduledTaskAction -Execute $ps -Argument '-NoProfile -ExecutionPolicy Bypass -File C:\hrm\backup.ps1')
Start-ScheduledTask HrmWorker
```
Sau đó kiểm tra: `C:\hrm\logs\worker.log`, `http://127.0.0.1:8080/health/ready`, `http://127.0.0.1:9465/health`.

## 8. Chưa làm / rủi ro còn lại
- Sandbox AI chưa được chạy thử từ đầu đến cuối; chưa có WorkRequest nào chạy thật.
- Backup chỉ nằm trên máy này; chưa có bản sao ra ngoài máy và chưa diễn tập restore.
- Chưa có TLS; API chỉ truy cập nội bộ.
- Docker Desktop phải bật "Start Docker Desktop when you sign in"; sau khi khởi động lại máy, Worker và DB chỉ hoạt động sau khi `phung` đăng nhập.
- Không có smoke/rollback tự động; version chỉ là nhãn `0.1.0-local`, không qua gate release (người dùng đã chấp nhận).
- Worker mount quyền điều khiển Docker (qua sandbox) nên máy này nên dành cho workload tin cậy.
- `deploy/release-policy.json` (`rollbackCompatibleFrom`) vẫn rỗng; chỉ liên quan khi dùng quy trình release chính thức.
- Thay đổi trong repo chưa commit: các file `deploy-log-*.md` và `deploy-notes-*.md` (mới), cùng các thay đổi có sẵn từ trước (plan 064, `ai/tools/speak.ps1`).

## 9. Vị trí file quan trọng (không in giá trị secret)
| Việc | Vị trí |
|---|---|
| Ứng dụng đang chạy | `C:\hrm\api`, `C:\hrm\worker` |
| Secret (API key gốc, token Worker) | `C:\hrm\secrets\` (ACL: Administrators, SYSTEM, phung) |
| Mật khẩu DB/Rabbit | `C:\hrm\infra\.env` |
| Bản gốc trước khi copy | `C:\Users\phung\hrm-deploy\` (nên xoá `secrets.txt`, `worker.env` ở đây sau khi chắc chắn bản trong `C:\hrm` ổn) |
| Backup | `C:\hrm\backup\` |
| Log Worker | `C:\hrm\logs\worker.log` |
| Script cài đặt | `C:\Users\phung\hrm-deploy\install.ps1` |
| Lệnh dựng lại DB schema | `C:\Users\phung\hrm-deploy\migrate.sql` |

## 10. Vận hành nhanh
- Xem trạng thái: `curl http://127.0.0.1:8080/api/version` và `/health/ready`.
- Khởi động lại Worker: `Stop-ScheduledTask HrmWorker; Start-ScheduledTask HrmWorker`.
- Backup thủ công: `Start-ScheduledTask HrmBackup`, rồi kiểm tra file mới trong `C:\hrm\backup`.
- Hạ tầng Docker: `docker compose -p hrm-iis ps` (trong `C:\hrm\infra`).
- Không xoá volume Docker (`down -v`): sẽ mất dữ liệu Postgres.
