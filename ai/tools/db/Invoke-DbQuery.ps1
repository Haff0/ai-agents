<#
.SYNOPSIS
  The only way an AI queries a database: runs one read-only .sql script through a connect file.

.DESCRIPTION
  Standard: ai/rules/database-access.md. The script must be saved under <sql-scripts-dir>; the connection comes from
  <db-connect-dir>/<Env> (or <Env>.ro when present). Both folders are the paths sqlScriptsDir and dbConnectDir in
  ai/project.json and cannot be overridden from the command line.
  Exit code: 0 ok, 1 error, 2 blocked by a filter.

.EXAMPLE
  pwsh ai/tools/db/Invoke-DbQuery.ps1 -Env <env> -File <sql-scripts-dir>/2026-01-31/check-orders.sql
.EXAMPLE
  pwsh ai/tools/db/Invoke-DbQuery.ps1 -Env <env> -File <file.sql> -ValidateOnly
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9_\-]+$')][string]$Env,
    [Parameter(Mandatory)][string]$File,
    [string]$Database,
    [ValidateRange(1, 10000)][int]$MaxRows = 200,
    [ValidateRange(1, 600)][int]$TimeoutSec = 60,
    [ValidateSet('table', 'list', 'json', 'csv')][string]$Format = 'table',
    [switch]$ValidateOnly
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReadOnlyRunner.ps1')

$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
$record = [ordered]@{ ts = (Get-Date).ToString('o'); env = $Env; database = $null; file = $File; sha256 = $null; decision = 'error'; detail = $null; rows = 0 }
$exitCode = 1
$activityWatch = [Diagnostics.Stopwatch]::StartNew()
$connect = $null

function Write-DbAudit {
    param($Record)
    $kit = Get-Content -Raw -LiteralPath (Join-Path $root 'ai\kit.json') | ConvertFrom-Json
    $dir = Join-Path $env:LOCALAPPDATA "$($kit.kitName)\db-audit"
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    Add-Content -LiteralPath (Join-Path $dir ((Get-Date).ToString('yyyy-MM-dd') + '.jsonl')) -Value ($Record | ConvertTo-Json -Compress) -Encoding utf8
}

try {
    $project = Get-Content -Raw -LiteralPath (Join-Path $root 'ai\project.json') | ConvertFrom-Json
    if (-not $project.paths.sqlScriptsDir -or -not $project.paths.dbConnectDir) { throw 'ai/project.json needs paths.sqlScriptsDir and paths.dbConnectDir.' }
    $scriptsDir = Join-Path $root $project.paths.sqlScriptsDir
    $connectDir = Join-Path $root $project.paths.dbConnectDir

    # A relative -File is taken from the current folder first, then from the workspace root.
    if (-not [IO.Path]::IsPathRooted($File) -and -not (Test-Path -LiteralPath $File)) { $File = Join-Path $root $File }
    $path = Resolve-DbScriptPath -File $File -ScriptsDir $scriptsDir
    $record.file = $path
    $text = [IO.File]::ReadAllText($path)
    $record.sha256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash

    $connectFile = @("$Env.ro", $Env) | ForEach-Object { Join-Path $connectDir $_ } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if (-not $connectFile) {
        throw "Unknown -Env '$Env'. Available: $((Get-DbEnvironment $connectDir).Name -join ', ')."
    }
    $connect = Read-DbConnectFile -Path $connectFile

    # Head filter: variables are expanded first, then the exact text to be executed is validated.
    $expanded = Expand-SqlVariable -Sql $text -Variables $connect.Variables
    if ($expanded.Errors.Count -gt 0) { throw [DbBlockedException]::new("Head filter: $($expanded.Errors -join ' ')") }
    $check = Test-ReadOnlySql -Sql $expanded.Sql
    if (-not $check.Allowed) { throw [DbBlockedException]::new("Head filter:`n  - $($check.Reasons -join "`n  - ")") }

    if ($ValidateOnly) {
        $record.decision = 'validated'
        "VALID (read-only): $($check.Batches.Count) batch(es). Nothing was run."
        $exitCode = 0
    }
    else {
        # Only the variable name is shown and logged; the database name stays inside the connect file.
        $record.database = if ($Database) { $Database } else { 'default' }
        $run = Invoke-ReadOnlyBatch -Connect $connect -Database (Resolve-DbName -Connect $connect -Variable $Database) -Batches $check.Batches `
            -MaxRows $MaxRows -TimeoutSec $TimeoutSec -RequireReadOnlyLogin:([bool]$project.database.requireReadOnlyLogin)
        "env=$Env database=$($record.database) tailCheck=$($run.TailCheck) rolledBack=yes"
        if ($run.CanWrite) { 'WARNING: this login has write permission. Only the client-side filters protect the database; use a read-only login.' }
        $index = 0
        foreach ($result in $run.Results) {
            $index++
            $record.rows += $result.Rows.Count
            "--- result $index ($($result.Rows.Count) row(s)$(if ($result.Truncated) { ", truncated at -MaxRows $MaxRows" }))"
            if ($result.Rows.Count -eq 0) { "columns: $($result.Columns -join ', ')"; continue }
            switch ($Format) {
                'json' { ConvertTo-Json -InputObject @($result.Rows) -Depth 3 }
                'csv' { $result.Rows | ConvertTo-Csv -NoTypeInformation }
                'list' { ($result.Rows | Format-List | Out-String -Width 400).TrimEnd() }
                default { ($result.Rows | Format-Table -AutoSize | Out-String -Width 400).TrimEnd() }
            }
        }
        $record.decision = 'ok'
        $exitCode = 0
    }
}
catch {
    $blocked = $_.Exception -is [DbBlockedException]
    $record.decision = if ($blocked) { 'blocked' } else { 'error' }
    $record.detail = Hide-ConnectValue $_.Exception.Message $connect
    $exitCode = if ($blocked) { 2 } else { 1 }
    [Console]::Error.WriteLine("$(if ($blocked) { 'BLOCKED' } else { 'ERROR' }): $($record.detail)")
}
finally {
    # An unaudited run is reported but does not hide the result.
    try { Write-DbAudit $record } catch { [Console]::Error.WriteLine("WARNING: audit record not written: $($_.Exception.Message)") }
    $activityWatch.Stop()
    try { . (Join-Path $PSScriptRoot '..\lib\AiActivityHelper.ps1'); Write-GatewayActivity -Category 'read' -Tool 'Invoke-DbQuery' -Target "$Env : $File" -Verdict $(if ($exitCode -eq 2) { 'blocked' } else { 'allowed' }) -Status $(if ($exitCode -eq 0) { 'ok' } elseif ($exitCode -eq 2) { 'blocked' } else { 'error' }) -DurationMs $activityWatch.ElapsedMilliseconds -ExitCode $exitCode -Cwd (Get-Location).Path -HintPath $File } catch { }
}
exit $exitCode
