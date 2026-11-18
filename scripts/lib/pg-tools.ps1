# Hàm dùng chung cho backup-postgres.ps1 / restore-postgres.ps1 (plan 018). Dot-source, không chạy trực tiếp.
# Chạy được trên Windows PowerShell 5.1 và PowerShell 7+ (Linux/macOS/Windows).
#
# Hai cách gọi công cụ Postgres:
#   - Local  : pg_dump / pg_restore / psql có trên PATH (hoặc truyền đường dẫn đầy đủ). Kết nối bằng tham số -h/-p/-U và biến
#              PGPASSWORD (mật khẩu KHÔNG bao giờ nằm trên dòng lệnh).
#   - Compose: chạy trong container `hrm-pgtools` (profile `ops` của docker-compose.yml), nối Postgres qua mạng compose.
#              Thư mục sao lưu của máy chủ được mount ở /backups trong container.

Set-StrictMode -Version 2.0

# Bảng dùng để đối chiếu số bản ghi giữa lúc sao lưu và sau khi khôi phục.
$script:ManifestTables = @('WorkRequests', 'AgentRuns', 'RoutingDecisionLogs', 'Projects', 'Tenants')

function Assert-DbName {
    param([string]$Name)
    # Tên database được ghép thẳng vào CREATE/DROP DATABASE nên chỉ nhận ký tự an toàn.
    if ($Name -notmatch '^[A-Za-z_][A-Za-z0-9_]{0,62}$') {
        throw "Tên database không hợp lệ: '$Name' (chỉ chữ, số, gạch dưới; không bắt đầu bằng số)."
    }
}

function New-PgContext {
    param(
        [string]$DbHost,
        [int]$Port,
        [string]$User,
        [string]$BackupDir,
        [switch]$Compose,
        [string]$PgDump = 'pg_dump',
        [string]$PgRestore = 'pg_restore',
        [string]$Psql = 'psql'
    )

    $connArgs = @()
    if (-not $Compose) {
        if ($DbHost) { $connArgs += @('-h', $DbHost) }
        if ($Port -gt 0) { $connArgs += @('-p', [string]$Port) }
        if ($User) { $connArgs += @('-U', $User) }
    }

    return [pscustomobject]@{
        Compose    = [bool]$Compose
        BackupDir  = $BackupDir
        ConnArgs   = $connArgs
        PgDump     = $PgDump
        PgRestore  = $PgRestore
        Psql       = $Psql
        RepoRoot   = (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
        ComposeProject = $env:HRM_COMPOSE_PROJECT
    }
}

# Đường dẫn của một tệp trong thư mục sao lưu, nhìn từ phía công cụ (trong container là /backups/<tên>).
function Get-ToolPath {
    param($Context, [string]$LocalPath)
    if ($Context.Compose) { return '/backups/' + (Split-Path -Leaf $LocalPath) }
    return $LocalPath
}

# Chạy một công cụ Postgres. Trả về @{ ExitCode; Output } (Output = các dòng stdout).
function Invoke-PgTool {
    param(
        $Context,
        [ValidateSet('pg_dump', 'pg_restore', 'psql')][string]$Tool,
        [string[]]$Arguments
    )

    $all = @($Context.ConnArgs) + @($Arguments)

    if ($Context.Compose) {
        $env:BACKUP_DIR = $Context.BackupDir
        Push-Location $Context.RepoRoot
        try {
            $composeArgs = @('compose')
            if ($Context.ComposeProject) { $composeArgs += @('--project-name', $Context.ComposeProject) }
            $composeArgs += @('--profile', 'ops', 'run', '--rm', '-T', '--no-deps', 'hrm-pgtools', $Tool) + $all
            $out = & docker @composeArgs
            $code = $LASTEXITCODE
        }
        finally { Pop-Location }
    }
    else {
        $exe = switch ($Tool) { 'pg_dump' { $Context.PgDump } 'pg_restore' { $Context.PgRestore } 'psql' { $Context.Psql } }
        $out = & $exe @all
        $code = $LASTEXITCODE
    }

    return [pscustomobject]@{ ExitCode = [int]$code; Output = @($out | ForEach-Object { [string]$_ }) }
}

# Chạy một câu SQL trả về giá trị đơn (psql -tA). Câu SQL không được chứa dấu nháy kép (PowerShell 5.1 làm mất chúng khi
# truyền cho chương trình ngoài); tên bảng/DB phân biệt hoa thường phải đi qua format('%I', ...).
function Invoke-PgSql {
    param($Context, [string]$Database, [string]$Sql)
    $result = Invoke-PgTool -Context $Context -Tool psql -Arguments @(
        '-X', '-A', '-t', '-v', 'ON_ERROR_STOP=1', '-d', $Database, '-c', $Sql)
    if ($result.ExitCode -ne 0) { throw "psql thất bại (mã $($result.ExitCode)) khi chạy: $Sql" }
    return $result.Output
}

# Số bản ghi các bảng chính (chỉ bảng đang tồn tại) → hashtable tên → số.
function Get-TableCounts {
    param($Context, [string]$Database)

    $names = ($script:ManifestTables | ForEach-Object { "'$_'" }) -join ','
    $sql = "SELECT t || '=' || (xpath('/row/c/text()', query_to_xml(format('select count(*) as c from public.%I', t), false, true, '')))[1]::text " +
           "FROM unnest(ARRAY[$names]) AS t WHERE to_regclass(format('public.%I', t)) IS NOT NULL"

    $counts = @{}
    foreach ($line in (Invoke-PgSql -Context $Context -Database $Database -Sql $sql)) {
        if ($line -match '^(\w+)=(\d+)$') { $counts[$Matches[1]] = [long]$Matches[2] }
    }
    return $counts
}

function Get-ManifestPath {
    param([string]$BackupFile)
    return $BackupFile + '.counts.json'
}

# Tên tệp sao lưu: <prefix>-<database>-<yyyyMMdd-HHmmss>Z.dump (UTC; sắp theo tên = sắp theo thời gian).
function New-BackupFileName {
    param([string]$Prefix, [string]$Database, [datetime]$UtcNow = [datetime]::UtcNow)
    return '{0}-{1}-{2}Z.dump' -f $Prefix, $Database, $UtcNow.ToString('yyyyMMdd-HHmmss')
}

# Các bản sao lưu của một database, mới nhất trước.
function Get-BackupFiles {
    param([string]$Dir, [string]$Prefix, [string]$Database)
    if (-not (Test-Path -LiteralPath $Dir)) { return @() }
    $pattern = '{0}-{1}-*Z.dump' -f $Prefix, $Database
    return @(Get-ChildItem -LiteralPath $Dir -File -Filter $pattern | Sort-Object Name -Descending)
}
