<#
.SYNOPSIS
  Khôi phục Postgres từ bản sao lưu của backup-postgres.ps1, kèm đối chiếu số bản ghi và chế độ "diễn tập" (plan 018).

.DESCRIPTION
  Ba cách dùng:
    1. Khôi phục thật:   -BackupFile <tệp> (hoặc -Latest) [-TargetDatabase <db>] [-CreateDatabase] [-Force] [-Verify]
       Nếu database đích đã có bảng thì từ chối, trừ khi có -Force (khi đó pg_restore --clean --if-exists GHI ĐÈ).
    2. Diễn tập (-Drill): từ chối khi database tạm đã tồn tại; khôi phục bản MỚI NHẤT vào database tạm "<Database>_restorecheck" (không đụng database thật), đối chiếu
       số bản ghi với tệp .counts.json lúc sao lưu, rồi xoá database tạm. Dùng để kiểm tra định kỳ rằng bản sao lưu dùng được.
    3. Chỉ kiểm tra (-Verify): sau khi khôi phục, so số bản ghi với manifest.

  Mật khẩu: biến môi trường PGPASSWORD. Kết nối mặc định theo PGHOST/PGPORT/PGUSER.

.PARAMETER Database           Database gốc: dùng để tìm bản mới nhất và làm tên đích mặc định (mặc định PGDATABASE/POSTGRES_DB/'hrm').
.PARAMETER TargetDatabase     Database đích (mặc định = -Database).
.PARAMETER Force              Cho phép ghi đè database đích đã có dữ liệu.
.PARAMETER KeepDrillDatabase  Không xoá database tạm sau -Drill (để điều tra khi lệch).

.EXAMPLE
  ./scripts/restore-postgres.ps1 -Drill -Database hrm -DbHost localhost -User hrm

.EXAMPLE
  ./scripts/restore-postgres.ps1 -Latest -Database hrm -Force -Verify -Compose

.NOTES
  Mã thoát: 0 thành công; 1 lỗi; 2 số bản ghi sau khôi phục không khớp manifest; 3 diễn tập nhưng không có manifest để đối chiếu.
#>
[CmdletBinding()]
param(
    [string]$BackupFile,
    [switch]$Latest,
    [string]$OutDir,
    [string]$Prefix = 'hrm',
    [string]$Database,
    [string]$TargetDatabase,
    [switch]$CreateDatabase,
    [switch]$Force,
    [switch]$Verify,
    [switch]$Drill,
    [switch]$KeepDrillDatabase,
    [string]$DbHost,
    [int]$Port = 0,
    [string]$User,
    [switch]$Compose,
    [string]$PgDump = 'pg_dump',
    [string]$PgRestore = 'pg_restore',
    [string]$Psql = 'psql'
)

$ErrorActionPreference = 'Stop'
$OutputEncoding = [System.Text.UTF8Encoding]::new()
[Console]::InputEncoding = [System.Text.UTF8Encoding]::new()
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new()
. (Join-Path (Join-Path $PSScriptRoot 'lib') 'pg-tools.ps1')

$exitCode = 0
$ctx = $null
$target = $null
$scratchCreated = $false

try {
    if (-not $Database) { $Database = if ($env:PGDATABASE) { $env:PGDATABASE } elseif ($env:POSTGRES_DB) { $env:POSTGRES_DB } else { 'hrm' } }
    Assert-DbName $Database

    if (-not $OutDir) { $OutDir = Join-Path (Split-Path -Parent $PSScriptRoot) 'backups' }
    if (Test-Path -LiteralPath $OutDir) { $OutDir = (Resolve-Path -LiteralPath $OutDir).Path }

    $ctx = New-PgContext -DbHost $DbHost -Port $Port -User $User -BackupDir $OutDir -Compose:$Compose `
        -PgDump $PgDump -PgRestore $PgRestore -Psql $Psql

    # --- Chọn tệp sao lưu ---
    if ($BackupFile) {
        if (-not (Test-Path -LiteralPath $BackupFile)) { throw "Không thấy tệp sao lưu: $BackupFile" }
        $file = (Resolve-Path -LiteralPath $BackupFile).Path
    }
    elseif ($Latest -or $Drill) {
        $newest = @(Get-BackupFiles -Dir $OutDir -Prefix $Prefix -Database $Database) | Select-Object -First 1
        if (-not $newest) { throw "Không có bản sao lưu '$Prefix-$Database-*.dump' trong '$OutDir'." }
        $file = $newest.FullName
    }
    else {
        throw 'Chỉ định -BackupFile <tệp>, -Latest hoặc -Drill.'
    }

    if ($Compose -and ((Split-Path -Parent $file) -ne $OutDir)) {
        throw "Với -Compose, tệp phải nằm trong thư mục sao lưu '$OutDir' (chỉ thư mục đó được mount vào container)."
    }

    # --- Chọn database đích ---
    if ($Drill) { $target = $Database + '_restorecheck' }
    elseif ($TargetDatabase) { $target = $TargetDatabase }
    else { $target = $Database }
    Assert-DbName $target

    Write-Host "Khôi phục '$([IO.Path]::GetFileName($file))' -> database '$target'$(if ($Drill) { ' (diễn tập)' })"

    $exists = (Invoke-PgSql -Context $ctx -Database 'postgres' -Sql "SELECT 1 FROM pg_database WHERE datname = '$target'") -contains '1'
    $overwrite = $false

    if ($Drill) {
        # Không bao giờ tự xóa DB tạm đã tồn tại: có thể thuộc người khác / phiên drill trước đang điều tra.
        # Muốn chạy lại, quản trị viên phải xác nhận và dọn thủ công DB này trước.
        if ($exists) {
            throw "Database diễn tập '$target' đã tồn tại. Từ chối tự DROP; kiểm tra rồi tự dọn database tạm trước khi chạy lại."
        }
        Invoke-PgSql -Context $ctx -Database 'postgres' -Sql "CREATE DATABASE $target" | Out-Null
        $scratchCreated = $true
    }
    elseif (-not $exists) {
        if (-not $CreateDatabase) { throw "Database '$target' chưa tồn tại; thêm -CreateDatabase để tạo." }
        Invoke-PgSql -Context $ctx -Database 'postgres' -Sql "CREATE DATABASE $target" | Out-Null
    }
    else {
        $tables = [int](Invoke-PgSql -Context $ctx -Database $target `
                -Sql "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public'" | Select-Object -First 1)
        if ($tables -gt 0) {
            if (-not $Force) {
                throw "Database '$target' đã có $tables bảng; khôi phục sẽ GHI ĐÈ. Thêm -Force nếu chắc chắn (nên dừng Api/Worker trước)."
            }
            $overwrite = $true
        }
    }

    # --- Khôi phục ---
    $restoreArgs = @('--no-owner', '--no-privileges', '--exit-on-error')
    if ($overwrite) { $restoreArgs += @('--clean', '--if-exists') }
    $restoreArgs += @('--dbname', $target, (Get-ToolPath $ctx $file))
    $restore = Invoke-PgTool -Context $ctx -Tool pg_restore -Arguments $restoreArgs
    if ($restore.ExitCode -ne 0) { throw "pg_restore thất bại (mã $($restore.ExitCode))." }
    Write-Host 'Đã khôi phục.'

    # --- Đối chiếu số bản ghi ---
    if ($Verify -or $Drill) {
        $manifestPath = Get-ManifestPath $file
        $actual = Get-TableCounts -Context $ctx -Database $target
        if (-not (Test-Path -LiteralPath $manifestPath)) {
            [Console]::Error.WriteLine("Không có manifest '$manifestPath' để đối chiếu số bản ghi.")
            if ($Drill) { $exitCode = 3 }
        }
        else {
            $expected = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
            $bad = 0
            foreach ($prop in $expected.counts.PSObject.Properties) {
                $want = [long]$prop.Value
                $got = if ($actual.ContainsKey($prop.Name)) { [long]$actual[$prop.Name] } else { -1 }
                $ok = ($want -eq $got)
                if (-not $ok) { $bad++ }
                Write-Host ('  {0,-22} sao lưu={1,-8} khôi phục={2,-8} {3}' -f $prop.Name, $want, $got, $(if ($ok) { 'OK' } else { 'LỆCH' }))
            }
            if ($bad -gt 0) { $exitCode = 2; [Console]::Error.WriteLine("Có $bad bảng lệch số bản ghi.") }
            else { Write-Host 'Số bản ghi khớp bản sao lưu.' }
        }
    }
}
catch {
    [Console]::Error.WriteLine("Khôi phục thất bại: $($_.Exception.Message)")
    $exitCode = 1
}
finally {
    # Diễn tập luôn dọn database tạm (trừ khi xin giữ lại để điều tra).
    if ($Drill -and $scratchCreated -and $ctx -and -not $KeepDrillDatabase) {
        try { Invoke-PgSql -Context $ctx -Database 'postgres' -Sql "DROP DATABASE IF EXISTS $target WITH (FORCE)" | Out-Null }
        catch { [Console]::Error.WriteLine("Không xoá được database tạm '$target': $($_.Exception.Message)") }
    }
}

exit $exitCode
