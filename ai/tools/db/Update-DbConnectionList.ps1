# Writes the list of database environments (paths.dbConnectionsDoc in ai/project.json) from the file NAMES in the
# connect folder. It never opens a connect file. The "note" column is typed by people and is kept on every run.
#   pwsh ai/tools/db/Update-DbConnectionList.ps1
#Requires -Version 7
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReadOnlyRunner.ps1')

$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
$project = Get-Content -Raw -LiteralPath (Join-Path $root 'ai\project.json') | ConvertFrom-Json
if (-not $project.paths.dbConnectDir -or -not $project.paths.dbConnectionsDoc) { throw 'ai/project.json needs paths.dbConnectDir and paths.dbConnectionsDoc.' }
$doc = Join-Path $root $project.paths.dbConnectionsDoc

$notes = @{}
if (Test-Path -LiteralPath $doc) {
    foreach ($line in Get-Content -LiteralPath $doc -Encoding utf8) {
        if ($line -match '^\|\s*`([A-Za-z0-9_\-]+)`\s*\|[^|]*\|(.*)\|\s*$') { $notes[$Matches[1]] = $Matches[2].Trim() }
    }
}

$environments = @(Get-DbEnvironment (Join-Path $root $project.paths.dbConnectDir))
$rows = foreach ($environment in $environments) {
    $readOnly = if ($environment.HasReadOnlyLogin) { 'có' } else { 'chưa' }
    "| ``$($environment.Name)`` | $readOnly | $($notes[$environment.Name]) |"
}

$text = @"
# Danh sách connection database

> Sinh bởi ``ai/tools/db/Update-DbConnectionList.ps1`` từ **tên file** trong ``$($project.paths.dbConnectDir)``. Chỉ sửa tay cột "Ghi chú"; các phần khác bị ghi đè.

**Không ai (AI) được mở, đọc, tìm trong, chép hay sửa bất kỳ file nào trong thư mục đó.** File connect chỉ được runner dùng để kết nối ngay trước khi chạy script:

``````powershell
pwsh ai/tools/db/Invoke-DbQuery.ps1 -Env <env> -File $($project.paths.sqlScriptsDir)/<yyyy-MM-dd>/<script>.sql
``````

Quy tắc đầy đủ: ``ai/rules/database-access.md``.

## $($environments.Count) môi trường

| ``-Env`` | Login chỉ đọc | Ghi chú (client, loại môi trường) |
|---|---|---|
$($rows -join "`n")
"@

[IO.File]::WriteAllText($doc, ($text -replace "`r`n", "`n") + "`n", [Text.UTF8Encoding]::new($false))
"Wrote $($environments.Count) environment(s) to $($project.paths.dbConnectionsDoc)."
