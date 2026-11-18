# aitask — dòng lệnh cho AI-Tool-Management

`aitask` là client của API WorkRequest (`Hrm.Api`): gửi yêu cầu cho AI CLI, theo dõi tiến độ theo thời gian thực,
huỷ/chạy lại và lấy kết quả (`result.json`) mà không phải gọi HTTP thủ công.

Plan: [`documentation/plans/done-verified/008-aitask-client-cli/008-aitask-client-cli.md`](../../documentation/plans/done-verified/008-aitask-client-cli/008-aitask-client-cli.md).

## Cài đặt

Chọn một trong hai cách (cả hai đều cho cùng một lệnh `aitask`).

**1. dotnet tool** (cần .NET 8 trở lên):

```bash
dotnet tool install --global aitask --add-source ./nupkg   # nupkg tạo bởi scripts/ci/pack-aitask.sh
aitask --help
dotnet tool update --global aitask --add-source ./nupkg    # nâng cấp
```

**2. Binary tự chứa** (không cần cài .NET): lấy artifact `aitask-<rid>` từ workflow *aitask CLI* trong CI
(`win-x64`, `linux-x64`, `osx-arm64`, `osx-x64`), giải nén rồi đặt vào `PATH`. Tự build:

```bash
bash scripts/ci/publish-aitask.sh linux-x64        # -> artifacts/aitask/linux-x64/aitask
bash scripts/ci/pack-aitask.sh                     # -> nupkg/aitask.<version>.nupkg
```

## Cấu hình

| Giá trị | Tham số | Biến môi trường | File `~/.aitask/config.json` |
|---------|---------|-----------------|------------------------------|
| URL API | `--url` | `AITASK_URL` | `url` |
| API key | `--api-key` (không khuyến khích) | `AITASK_API_KEY` | `apiKey` |

Ưu tiên: **tham số > biến môi trường > file**. Xem giá trị đang hiệu lực và nguồn của nó bằng `aitask config`
(không bao giờ in key).

```bash
aitask login --url https://aitask.example.com     # hỏi key (ẩn), kiểm tra với API rồi mới lưu
echo "$KEY" | aitask login --url https://aitask.example.com   # hoặc đưa key qua stdin
aitask logout                                     # xoá key khỏi file, giữ URL
```

Bảo mật:

- Key **không** được in ra stdout/stderr/log và không bao giờ nằm trong URL; chỉ đi trong header `X-Api-Key`.
- File cấu hình chỉ chủ sở hữu đọc được: Unix mode `600` (thư mục `700`), Windows tắt kế thừa ACL và chỉ cấp quyền cho
  người dùng hiện tại. Nếu file bị mở rộng quyền, `aitask` cảnh báo kèm lệnh `chmod 600`.
- `--api-key` còn lưu lại trong lịch sử shell và danh sách tiến trình nên có cảnh báo; ưu tiên `login` hoặc biến môi trường.
- Cảnh báo khi gửi key qua `http://` tới máy không phải loopback.

## Lệnh

| Lệnh | Việc |
|------|------|
| `aitask submit "<prompt>"` | Gửi yêu cầu, in `id`. `-` đọc prompt từ stdin. |
| `aitask status <id>` | Trạng thái hiện tại + các lần chạy. |
| `aitask list` | Bảng các yêu cầu (mới nhất trước); `--status`, `--skip`, `--take`. |
| `aitask result <id>` | Kết quả: tóm tắt, file đổi, kiểm thử; `--out result.json` lưu `result.json` của lần chạy. |
| `aitask watch <id>` | Theo dõi realtime (SSE) tới khi kết thúc. |
| `aitask cancel <id>` | Huỷ yêu cầu đang chờ/đang chạy. `--wait` đợi tới `Cancelled`. |
| `aitask retry <id>` | Chạy lại yêu cầu `Failed`/`Cancelled`. `--mode append` (mặc định, thêm một run vào request cũ) hoặc `--mode new`. |
| `aitask login` / `logout` / `config` | Quản lý cấu hình (xem trên). |
| `aitask completion <bash\|zsh\|powershell>` | In script tự hoàn thành lệnh. |

Tuỳ chọn toàn cục: `--url`, `--api-key`, `--json` (đầu ra máy đọc), `--help`, `--version`.

`submit` nhận thêm `--title`, `--repo`, `--branch`, `--mode implement|analyze`, `--idempotency-key`,
`--wait`, `--timeout <giây>` (mặc định 1800, `0` = không giới hạn), `--poll <giây>` và `--out <file>`.
`retry` và `cancel` dùng cùng bộ `--wait/--timeout/--poll/--out`.

### Mã thoát

| Mã | Ý nghĩa |
|----|---------|
| 0 | Thành công (request `Completed`, hoặc lệnh truy vấn/thao tác xong) |
| 1 | Lỗi chung (không tìm thấy, xung đột trạng thái, hết thời gian chờ, request chưa kết thúc khi `result`) |
| 2 | Sai tham số / cú pháp / cấu hình thiếu (kể cả API trả 400) |
| 3 | Request kết thúc ở `Failed` |
| 4 | Request kết thúc ở `Cancelled` |
| 5 | Lỗi mạng, xác thực (401/403), quá giới hạn tốc độ (429) hoặc máy chủ lỗi (5xx) |
| 130 | Bị ngắt bằng Ctrl+C |

`status` và `list` luôn trả 0 khi truy vấn được; dùng `result`, `watch` hoặc `--wait` để lấy mã theo trạng thái cuối.

## Ví dụ end-to-end

```console
$ export AITASK_URL=https://aitask.example.com
$ aitask login                       # nhập key một lần, lưu vào ~/.aitask/config.json
API key: ********
logged in to https://aitask.example.com/; API key saved to /home/me/.aitask/config.json

$ id=$(aitask submit "Thêm endpoint GET /health trả 200" --repo https://github.com/org/repo.git --branch main)
$ echo "$id"
0f0f0f0f-1111-2222-3333-444444444444

$ aitask watch "$id"                 # theo dõi tới khi xong; thoát 0 nếu Completed
status: Queued
status: Running
status: Completed
summary: Đã thêm endpoint /health

$ aitask result "$id" --out result.json
id: 0f0f0f0f-1111-2222-3333-444444444444
title: Thêm endpoint GET /health trả 200
status: Completed
repo: https://github.com/org/repo.git @ main
mode: implement
summary: Đã thêm endpoint /health
runs:
  #  CLI/MODEL      TIER  STATUS     DURATION
  1  claude/sonnet  T2    Completed  42s
files changed:
  added     src/Hrm.Api/Health.cs
verification:
  pass  dotnet build (exit 0)
  pass  dotnet test (exit 0)
acceptance: 2/2 criteria met
saved result.json of run 8c1f... to result.json
```

Gửi và chờ trong một lệnh (tiến trình ra stderr, kết quả ra stdout):

```bash
aitask submit "Sửa lỗi trùng thanh toán" --repo https://github.com/org/repo.git --wait --timeout 3600
echo $?        # 0 Completed | 3 Failed | 4 Cancelled | 1 hết thời gian chờ
```

Huỷ và chạy lại:

```bash
aitask cancel "$id" --wait           # đợi tới Cancelled (mã 0)
aitask retry "$id"                   # in id để theo dõi tiếp
aitask retry "$id" --mode new --wait # tạo request mới từ nội dung cũ rồi chờ
```

### Dùng trong script / CI

`--json` in đúng JSON của API (giữ nguyên cả trường client chưa biết); `watch --json` in mỗi sự kiện trên một dòng:

```bash
aitask list --status Running --json | jq -r '.items[].id'
aitask result "$id" --json | jq -r '.runs[-1].resultJson | fromjson | .files_changed[].path'
```

`--idempotency-key` làm cho `submit` an toàn khi phải gọi lại sau lỗi mạng: cùng key thì chỉ tạo một request.

## Mất kết nối và giới hạn tốc độ

- `watch`/`--wait` dùng luồng SSE và tự kết nối lại khi mất mạng hoặc server đóng luồng: chờ 1s, 2s, 4s… tối đa 30s,
  tôn trọng `Retry-After` khi bị 429, bỏ cuộc (mã 5) sau 10 lần liên tiếp không nhận thêm sự kiện nào. Luồng im lặng quá
  60s (server gửi heartbeat mỗi 15s) được coi là đứt.
- Nếu proxy đệm (buffer) SSE, thêm `--poll 3` để hỏi trạng thái mỗi 3 giây. API giới hạn mặc định 30 yêu cầu/phút cho mỗi
  key, nên đừng đặt chu kỳ polling dưới 2 giây.
- Mọi yêu cầu kèm header `X-Hrm-Contract-Version` và `User-Agent: aitask/<phiên bản>`.

## Tự hoàn thành lệnh

```bash
source <(aitask completion bash)                        # thêm vào ~/.bashrc
source <(aitask completion zsh)                         # thêm vào ~/.zshrc (sau compinit)
aitask completion powershell | Out-String | Invoke-Expression   # thêm vào $PROFILE
```

Script được sinh từ chính cây lệnh nên luôn khớp với phiên bản đang cài.

## Giới hạn hiện tại

- API chưa lưu/trả bản diff (patch): `result` hiện lấy `result.json` do AI sinh ra (danh sách file đổi, kết quả kiểm thử).
  Khi plan 011 đẩy nhánh/mở PR, kết quả sẽ nằm ở nhánh `ai/<id>`.
- Sự kiện SSE hiện chỉ gồm đổi trạng thái (chưa có dòng log của AI CLI).
- Header `X-Hrm-Contract-Version` đã được gửi nhưng server chưa kiểm tra.

## Phát triển

```bash
dotnet build -warnaserror
dotnet test --filter "Category!=Integration"      # test CLI nằm trong tests/Hrm.Tests/Cli
```

Mã nguồn: `Client/` (typed client, SSE, theo dõi + kết nối lại), `Commands/` (từng lệnh), `Config/` (cấu hình + file quyền
hạn chế), `Output/` (bảng, trình bày kết quả). DTO dùng chung với API nằm trong `src/Hrm.Contracts/WorkRequests/`; test
`ContractTests` canh lệch giữa DTO của server và client.

## Plan preview

`aitask preview --file request.json` shows plan/routing/cost without coding execution. Add `--run` to confirm submission, or `--run --yes --json` for explicit noninteractive submission. Input JSON uses title/description and optional projectId/repoUrl/branch/mode/useContext. See [preview API and limits](../../documentation/ai-execution/plan-preview.md).

## API v1 and cursor pages

Commands use `/api/v1/work-requests`. Use `aitask list --limit 100`, then pass the reported `nextCursor` with `--cursor`; JSON mode returns `{items,nextCursor}`. Keep filters unchanged. `--skip` temporarily uses the deprecated legacy offset alias. HTTP errors now include `[errorCode]` and `traceId`, while older problem bodies remain readable. Redirects are rejected by the default transport. See [API contract](../../documentation/api/api-contract.md).
