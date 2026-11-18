<#
.SYNOPSIS
  Sao lưu Postgres bằng pg_dump (định dạng custom), kiểm tra bản sao và xoay vòng N bản (plan 018).

.DESCRIPTION
  Tạo <OutDir>/<Prefix>-<Database>-<yyyyMMdd-HHmmss>Z.dump (giờ UTC), kèm <tên>.counts.json ghi số bản ghi các bảng chính
  lúc sao lưu (restore-postgres.ps1 -Verify dùng để đối chiếu). Sau khi tạo bản mới và kiểm tra `pg_restore --list` thành
  công mới xoá các bản cũ vượt quá -Keep, nên một lần sao lưu hỏng không bao giờ làm mất bản tốt gần nhất.

  Mật khẩu: đặt biến môi trường PGPASSWORD (không có tham số mật khẩu để khỏi lộ trong lịch sử lệnh/danh sách tiến trình).
  Mặc định kết nối theo biến libpq: PGHOST, PGPORT, PGUSER, PGDATABASE.

.PARAMETER OutDir      Thư mục lưu (mặc định: <gốc repo>/backups, đã được .gitignore).
.PARAMETER Keep        Số bản giữ lại cho mỗi database (>= 1, mặc định 7).
.PARAMETER Database    Tên database (mặc định PGDATABASE, rồi POSTGRES_DB, rồi 'hrm').
.PARAMETER Compose     Chạy pg_dump trong container hrm-pgtools (profile ops của docker-compose.yml) thay vì công cụ cục bộ.
.PARAMETER PgDump      Đường dẫn pg_dump cục bộ (mặc định lấy từ PATH). PgRestore/Psql tương tự.

.EXAMPLE
  $env:PGPASSWORD = '...'; ./scripts/backup-postgres.ps1 -DbHost localhost -Port 5432 -User hrm -Database hrm -Keep 14

.EXAMPLE
  ./scripts/backup-postgres.ps1 -Compose -Database hrm     # dùng container hrm-pgtools, nối Postgres trong mạng compose

.NOTES
  Mã thoát: 0 thành công; 1 lỗi (không để lại bản sao dở dang).
#>
[CmdletBinding()]
param(
    [string]$OutDir,
    [int]$Keep = 7,
    [string]$Prefix = 'hrm',
    [string]$DbHost,
    [int]$Port = 0,
    [string]$User,
    [string]$Database,
    [switch]$Compose,
    [string]$PgDump = 'pg_dump',
    [string]$PgRestore = 'pg_restore',
    [string]$Psql = 'psql'
)

$ErrorActionPreference = 'Stop'
. (Join-Path (Join-Path $PSScriptRoot 'lib') 'pg-tools.ps1')

try {
    if ($Keep -lt 1) { throw '-Keep phải >= 1 (không cho phép xoá hết bản sao lưu).' }
    if ($Prefix -notmatch '^[A-Za-z0-9_]+$') { throw "-Prefix chỉ gồm chữ, số, gạch dưới (hiện tại '$Prefix')." }

    if (-not $Database) { $Database = if ($env:PGDATABASE) { $env:PGDATABASE } elseif ($env:POSTGRES_DB) { $env:POSTGRES_DB } else { 'hrm' } }
    Assert-DbName $Database

    if (-not $OutDir) { $OutDir = Join-Path (Split-Path -Parent $PSScriptRoot) 'backups' }
    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
    $OutDir = (Resolve-Path -LiteralPath $OutDir).Path

    $ctx = New-PgContext -DbHost $DbHost -Port $Port -User $User -BackupDir $OutDir -Compose:$Compose `
        -PgDump $PgDump -PgRestore $PgRestore -Psql $Psql

    $name = New-BackupFileName -Prefix $Prefix -Database $Database
    $file = Join-Path $OutDir $name
    if (Test-Path -LiteralPath $file) { throw "Bản sao lưu '$name' đã tồn tại (chạy hai lần trong cùng một giây?)." }
    $manifest = Get-ManifestPath $file

    Write-Host "Sao lưu database '$Database' -> $file"

    $dump = Invoke-PgTool -Context $ctx -Tool pg_dump -Arguments @(
        '--format=custom', '--no-owner', '--no-privileges', '--dbname', $Database, '--file', (Get-ToolPath $ctx $file))
    if ($dump.ExitCode -ne 0) { throw "pg_dump thất bại (mã $($dump.ExitCode))." }

    if (-not (Test-Path -LiteralPath $file) -or (Get-Item -LiteralPath $file).Length -eq 0) {
        throw 'pg_dump báo thành công nhưng không tạo ra tệp (hoặc tệp rỗng).'
    }

    # Kiểm tra bản sao đọc được (mục lục hợp lệ) TRƯỚC khi xoá bản cũ.
    $list = Invoke-PgTool -Context $ctx -Tool pg_restore -Arguments @('--list', (Get-ToolPath $ctx $file))
    if ($list.ExitCode -ne 0) { throw "pg_restore --list không đọc được bản sao lưu (mã $($list.ExitCode))." }

    $counts = Get-TableCounts -Context $ctx -Database $Database
    $payload = [ordered]@{
        database   = $Database
        createdUtc = [datetime]::UtcNow.ToString('o')
        file       = $name
        sizeBytes  = (Get-Item -LiteralPath $file).Length
        counts     = $counts
    }
    ($payload | ConvertTo-Json -Depth 4) | Set-Content -LiteralPath $manifest -Encoding UTF8

    # Xoay vòng: chỉ sau khi bản mới đã hợp lệ.
    $all = @(Get-BackupFiles -Dir $OutDir -Prefix $Prefix -Database $Database)
    $stale = @($all | Select-Object -Skip $Keep)
    foreach ($old in $stale) {
        Remove-Item -LiteralPath $old.FullName -Force
        $oldManifest = Get-ManifestPath $old.FullName
        if (Test-Path -LiteralPath $oldManifest) { Remove-Item -LiteralPath $oldManifest -Force }
        Write-Host "Xoá bản cũ: $($old.Name)"
    }

    $summary = ($counts.GetEnumerator() | Sort-Object Name | ForEach-Object { '{0}={1}' -f $_.Name, $_.Value }) -join ', '
    Write-Host "Xong: $name ($((Get-Item -LiteralPath $file).Length) byte); giữ $([Math]::Min($Keep, $all.Count)) bản. Số bản ghi: $summary"
    exit 0
}
catch {
    # Không dùng Write-Error: với $ErrorActionPreference = 'Stop' nó ném lỗi và script không tới được `exit 1`.
    [Console]::Error.WriteLine("Sao lưu thất bại: $($_.Exception.Message)")
    # Không để lại bản dở dang/không kiểm tra được.
    if ((Get-Variable -Name file -ErrorAction SilentlyContinue) -and $file -and (Test-Path -LiteralPath $file)) {
        Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue
    }
    exit 1
}
