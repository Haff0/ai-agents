# Summarises benchmark results: one row per case x variant, then the average per variant.
#
#   pwsh -NoProfile -File ai/tools/bench/Compare-BenchRuns.ps1 [-Run <run id>[,<run id>]] [-Json]
#
# Without -Run it reads the latest run. Quality columns are proxies: file recall/precision against the real commit
# and the case's mustContain patterns. Read candidate.diff next to reference.diff before trusting a "better" variant.

param(
    [string[]]$Run,
    [switch]$Json
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BenchCommon.ps1')

$resultsRoot = Join-Path (Get-BenchHome) 'results'
if (-not $Run -and (Test-Path $resultsRoot)) { $Run = @(Get-ChildItem $resultsRoot -Directory | Sort-Object Name | Select-Object -Last 1 -ExpandProperty Name) }
if (-not $Run) { Write-BenchJson @{ ok = $false; error = "no runs under $resultsRoot" }; exit 1 }

$rows = foreach ($id in $Run) {
    foreach ($file in Get-ChildItem (Join-Path $resultsRoot $id) -Recurse -Filter result.json) {
        $r = Get-Content $file.FullName -Raw | ConvertFrom-Json
        [pscustomobject]@{
            run       = $id
            case      = $r.case
            variant   = $r.variant
            status    = if ($r.error) { 'error' } elseif ($r.setupOnly) { 'setup' } elseif ($r.process.timedOut) { 'timeout' } else { $r.usage.subtype }
            turns     = $r.usage.turns
            minutes   = if ($r.process.wallMs) { [math]::Round($r.process.wallMs / 60000, 1) } else { $null }
            costUsd   = if ($null -ne $r.usage.costUsd) { [math]::Round($r.usage.costUsd, 2) } else { $null }
            newTokK   = if ($r.usage.newTokens) { [math]::Round($r.usage.newTokens / 1000) } else { $null }
            recall    = $r.score.fileRecall
            precision = $r.score.filePrecision
            checks    = $r.score.mustContain
        }
    }
}

$avg = $rows | Where-Object { $_.status -notin 'error', 'setup' } | Group-Object variant | ForEach-Object {
    $g = $_.Group
    [pscustomobject]@{
        variant   = $_.Name
        runs      = $g.Count
        turns     = [math]::Round(($g | Measure-Object turns -Average).Average, 1)
        minutes   = [math]::Round(($g | Measure-Object minutes -Average).Average, 1)
        costUsd   = [math]::Round(($g | Measure-Object costUsd -Average).Average, 2)
        newTokK   = [math]::Round(($g | Measure-Object newTokK -Average).Average)
        recall    = [math]::Round(($g | Where-Object { $null -ne $_.recall } | Measure-Object recall -Average).Average, 2)
        precision = [math]::Round(($g | Measure-Object precision -Average).Average, 2)
    }
}

if ($Json) { @{ ok = $true; rows = @($rows); byVariant = @($avg) } | ConvertTo-Json -Depth 5 -Compress; exit 0 }
$rows | Sort-Object case, variant | Format-Table -AutoSize | Out-String -Width 200
'Average per variant:'
$avg | Format-Table -AutoSize | Out-String -Width 200
