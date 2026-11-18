<#
.SYNOPSIS
  Sinh SQL tạo dữ liệu Haff (ChatBindings, ChatGrants) từ .env.local, thay cho việc gọi admin API.

.DESCRIPTION
  Chỉ ĐỌC file env và GHI một file .sql; không kết nối DB, không gọi Rocket, không in token/secret.
  Chạy file .sql bằng role chủ schema (ví dụ postgres trong Supabase SQL Editor), không dùng role app.
  SQL idempotent: chạy lại không tạo binding trùng, grant được cập nhật theo (BindingId, RocketUserId).
  Ghi trực tiếp vào bảng nên KHÔNG có audit record `chat.create` / `chat.grant` như admin API.

  Key env đọc (connection theo -ConnectionIndex):
    RocketChat__Connections__<i>__Id, __TenantId, __UserId, __RoomIds__<n>

.PARAMETER Active
  Tạo binding với receive/send bật sẵn. Mặc định paused giống admin API; khi đó chạy lại với -Active
  (hoặc PATCH binding) để bật.

.EXAMPLE
  pwsh -File scripts/haff-seed.ps1 -EnvFile C:\Users\user\source\repos\AI-Tool\.env.local
  pwsh -File scripts/haff-seed.ps1 -EnvFile .env.local -Active -GrantUser 'abc123:alice'
#>
param(
    [string]$EnvFile,
    [int]$ConnectionIndex = 0,
    [ValidatePattern('\A[A-Za-z0-9_-]{1,128}\z')]
    [string]$RoomId,
    [ValidateSet('c', 'p')]
    [string]$RoomKind = 'p',
    [ValidatePattern('\A[A-Za-z0-9_.@:-]{1,200}\z')]
    [string]$SubjectId = 'haff-owner',
    # Thêm người được gọi Haff, dạng '<rocketUserId>' hoặc '<rocketUserId>:<subjectId>'.
    [string[]]$GrantUser = @(),
    [switch]$Active,
    [string]$OutFile = (Join-Path ([IO.Path]::GetTempPath()) 'haff-seed.sql')
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')

if (-not $EnvFile) {
    $EnvFile = Join-Path $root '.env.local'
    if (-not (Test-Path -LiteralPath $EnvFile)) {
        # Worktree không có .env.local (gitignore): lấy ở checkout chính.
        $common = (git -C $root rev-parse --git-common-dir) 2>$null
        if ($common) {
            # --git-common-dir trả đường dẫn tuyệt đối (worktree) hoặc tương đối (checkout chính).
            $main = Split-Path ([IO.Path]::GetFullPath($common, $root.Path)) -Parent
            $EnvFile = Join-Path $main '.env.local'
        }
    }
}
if (-not (Test-Path -LiteralPath $EnvFile)) { throw "Không thấy env file: $EnvFile (truyền -EnvFile)." }

# Cùng quy tắc nạp với scripts/run-local.ps1: KEY=VALUE, bỏ dòng trống và dòng bắt đầu bằng '#'.
$envMap = @{}
foreach ($raw in Get-Content -LiteralPath $EnvFile) {
    $line = $raw.Trim()
    if ($line -eq '' -or $line.StartsWith('#')) { continue }
    $i = $line.IndexOf('=')
    if ($i -lt 1) { continue }
    $envMap[$line.Substring(0, $i).Trim()] = $line.Substring($i + 1).Trim()
}

$prefix = "RocketChat__Connections__$ConnectionIndex"
function Get-Required([string]$suffix) {
    $key = "${prefix}__$suffix"
    if (-not $envMap.ContainsKey($key) -or [string]::IsNullOrWhiteSpace($envMap[$key])) {
        throw "Thiếu $key trong $EnvFile."
    }
    $envMap[$key]
}

$idPattern = '\A[A-Za-z0-9_-]{1,128}\z'   # cùng regex với RocketChatClient.ValidId
$connectionId = Get-Required 'Id'
$tenantId = Get-Required 'TenantId'
$ownerUserId = Get-Required 'UserId'

if ($connectionId -notmatch '\A[A-Za-z0-9_-]{1,64}\z') { throw "ConnectionId không hợp lệ: $connectionId" }
$tenantGuid = [guid]::Empty
if (-not [guid]::TryParse($tenantId, [ref]$tenantGuid) -or $tenantGuid -eq [guid]::Empty) {
    throw "TenantId phải là GUID khác rỗng: $tenantId"
}
if ($ownerUserId -notmatch $idPattern) { throw "UserId không hợp lệ." }

if (-not $RoomId) {
    $RoomId = Get-Required 'RoomIds__0'
}
else {
    $allowed = @($envMap.Keys | Where-Object { $_ -like "${prefix}__RoomIds__*" } | ForEach-Object { $envMap[$_] })
    if ($allowed -notcontains $RoomId) { throw "RoomId '$RoomId' không nằm trong RoomIds của connection '$connectionId'." }
}
if ($RoomId -notmatch $idPattern) { throw "RoomId không hợp lệ." }

# Grant: chủ PAT luôn có; thêm người khác nếu được yêu cầu.
$grants = [ordered]@{ $ownerUserId = $SubjectId }
foreach ($g in $GrantUser) {
    $parts = $g.Split(':', 2)
    $user = $parts[0]
    $subject = if ($parts.Count -gt 1 -and $parts[1]) { $parts[1] } else { $SubjectId }
    if ($user -notmatch $idPattern) { throw "Rocket user ID không hợp lệ trong -GrantUser: '$g'" }
    if ($subject -notmatch '\A[A-Za-z0-9_.@-]{1,200}\z') { throw "SubjectId không hợp lệ trong -GrantUser: '$g'" }
    $grants[$user] = $subject
}
if ($grants.Count -gt 100) { throw 'Tối đa 100 grant mỗi binding.' }

# Mọi giá trị chèn vào SQL đã qua regex chỉ cho [A-Za-z0-9_.@:-], nên không cần escape thêm.
$paused = if ($Active) { 'false' } else { 'true' }
$tenant = $tenantGuid.ToString()

$sql = New-Object System.Text.StringBuilder
[void]$sql.AppendLine("-- Sinh bởi scripts/haff-seed.ps1 lúc $([DateTime]::UtcNow.ToString('u')). Chạy bằng role chủ schema.")
[void]$sql.AppendLine("-- Connection '$connectionId', room '$RoomId' ($RoomKind), tenant $tenant, receive/send paused=$paused.")
[void]$sql.AppendLine('BEGIN;')
[void]$sql.AppendLine("SELECT set_config('app.bypass_rls', 'on', true);")
[void]$sql.AppendLine('')
[void]$sql.AppendLine('INSERT INTO "ChatBindings"')
[void]$sql.AppendLine('  ("Id","TenantId","ConnectionId","RoomId","RoomKind","ProjectId","ReceivePaused","SendPaused","Disconnected",')
[void]$sql.AppendLine('   "CreatedUtc","AcceptAfterUtc","CheckpointUtc","NextPollUtc","LastError","Failures","Version")')
[void]$sql.AppendLine("VALUES (gen_random_uuid(), '$tenant', '$connectionId', '$RoomId', '$RoomKind', NULL, true, true, false,")
[void]$sql.AppendLine('        now(), now(), now(), now(), NULL, 0, 1)')
[void]$sql.AppendLine('ON CONFLICT ("ConnectionId","RoomId") DO NOTHING;')
[void]$sql.AppendLine('')

foreach ($user in $grants.Keys) {
    $subject = $grants[$user]
    [void]$sql.AppendLine('INSERT INTO "ChatGrants" ("Id","TenantId","BindingId","RocketUserId","SubjectId","Support","ProjectRead","WorkCreate")')
    [void]$sql.AppendLine("SELECT gen_random_uuid(), b.""TenantId"", b.""Id"", '$user', '$subject', true, false, false")
    [void]$sql.AppendLine("FROM ""ChatBindings"" b WHERE b.""ConnectionId"" = '$connectionId' AND b.""RoomId"" = '$RoomId' AND b.""TenantId"" = '$tenant' AND NOT b.""Disconnected""")
    [void]$sql.AppendLine('ON CONFLICT ("BindingId","RocketUserId") DO UPDATE SET "SubjectId" = EXCLUDED."SubjectId", "Support" = true;')
    [void]$sql.AppendLine('')
}

if ($Active) {
    [void]$sql.AppendLine('-- Bật nhận và gửi (tương đương PATCH receivePaused=false, sendPaused=false).')
    [void]$sql.AppendLine('UPDATE "ChatBindings" SET "ReceivePaused" = false, "SendPaused" = false, "LastError" = NULL, "Failures" = 0,')
    [void]$sql.AppendLine('  "NextPollUtc" = now(), "Version" = "Version" + 1')
    [void]$sql.AppendLine("WHERE ""ConnectionId"" = '$connectionId' AND ""RoomId"" = '$RoomId' AND ""TenantId"" = '$tenant' AND NOT ""Disconnected""")
    [void]$sql.AppendLine('  AND ("ReceivePaused" OR "SendPaused");')
    [void]$sql.AppendLine('')
}

[void]$sql.AppendLine('COMMIT;')
[void]$sql.AppendLine('')
[void]$sql.AppendLine('-- Kiểm tra kết quả.')
[void]$sql.AppendLine('SELECT b."Id", b."ConnectionId", b."RoomId", b."RoomKind", b."ReceivePaused", b."SendPaused", b."Disconnected", g."RocketUserId", g."SubjectId", g."Support"')
[void]$sql.AppendLine('FROM "ChatBindings" b LEFT JOIN "ChatGrants" g ON g."BindingId" = b."Id"')
[void]$sql.AppendLine("WHERE b.""ConnectionId"" = '$connectionId' AND b.""RoomId"" = '$RoomId';")

$outDir = Split-Path -Parent $OutFile
if ($outDir -and -not (Test-Path -LiteralPath $outDir)) { New-Item -ItemType Directory -Path $outDir | Out-Null }
Set-Content -LiteralPath $OutFile -Value $sql.ToString() -Encoding utf8

Write-Host "Đã ghi SQL: $OutFile"
Write-Host "  connection=$connectionId room=$RoomId kind=$RoomKind tenant=$tenant"
Write-Host "  grants: $($grants.Keys -join ', ')"
Write-Host "  trạng thái: $(if ($Active) { 'ACTIVE (receive+send bật)' } else { 'PAUSED (bật sau bằng -Active hoặc PATCH)' })"
Write-Host 'Việc tiếp theo: mở file, đọc, dán vào Supabase SQL Editor (role postgres) rồi Run. Script này không tự chạy SQL.'
