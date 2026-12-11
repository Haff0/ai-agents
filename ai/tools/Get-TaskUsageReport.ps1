# Per-task tokens and minutes from the rows Record-TaskUsage.ps1 writes (Finish-Task.ps1 adds one per milestone),
# and the averages before and after a cut-off date (for example the day the harness was trimmed).
#
#   pwsh -NoProfile -File ai/tools/Get-TaskUsageReport.ps1 [-Cutoff 2026-12-10] [-Last 10] [-Json]
#
# Rows of one session are cumulative: the work between two rows goes to the later row's task, so a session that
# handles several tasks is split between them. A task is "after" when its first row is on or after -Cutoff.
# newTok = input + cache write + output (cache reads are listed apart: cheap, but they grow with context size).

param(
    [datetime]$Cutoff,
    [int]$Last = 0,
    [string]$DataFile = (Join-Path $env:LOCALAPPDATA 'AiKit/metrics/task-usage.jsonl'),
    [switch]$Json
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path $DataFile)) { '{"ok":false,"error":"no usage rows yet: Finish-Task.ps1 writes them"}'; exit 1 }

$rows = @(Get-Content $DataFile | Where-Object { $_.Trim() } | ForEach-Object { $_ | ConvertFrom-Json } |
    Sort-Object session, { [datetime]$_.at })

$tasks = @{}
$prev = $null
foreach ($r in $rows) {
    $base = if ($prev -and $prev.session -eq $r.session) { $prev } else { $null }
    $key = "$($r.source)/$($r.id)"
    if (-not $tasks.ContainsKey($key)) {
        $tasks[$key] = [ordered]@{ task = $key; first = [datetime]$r.at; milestones = 0; sessions = @{}; calls = 0L; newTok = 0L; cacheRead = 0L; activeMin = 0.0; wallMin = 0.0 }
    }
    $t = $tasks[$key]
    $t.milestones++
    $t.sessions[$r.session] = 1
    if ([datetime]$r.at -lt $t.first) { $t.first = [datetime]$r.at }
    $t.calls += $r.calls - $(if ($base) { $base.calls } else { 0 })
    $t.newTok += ($r.input + $r.cacheWrite + $r.output) - $(if ($base) { $base.input + $base.cacheWrite + $base.output } else { 0 })
    $t.cacheRead += $r.cacheRead - $(if ($base) { $base.cacheRead } else { 0 })
    $t.activeMin += $r.activeMinutes - $(if ($base) { $base.activeMinutes } else { 0 })
    $t.wallMin += $r.wallMinutes - $(if ($base) { $base.wallMinutes } else { 0 })
    $prev = $r
}

$list = @($tasks.Values | Sort-Object first | ForEach-Object {
        $era = if ($Cutoff) { if ($_.first -ge $Cutoff) { 'after' } else { 'before' } } else { '' }
        [pscustomobject]@{
            task = $_.task; first = $_.first.ToString('yyyy-MM-dd'); era = $era; sessions = $_.sessions.Count; milestones = $_.milestones
            calls = $_.calls; newTokK = [long][math]::Round($_.newTok / 1000); cacheReadK = [long][math]::Round($_.cacheRead / 1000)
            activeMin = [math]::Round($_.activeMin, 1); wallMin = [math]::Round($_.wallMin, 1)
        }
    })
if ($Last -gt 0) { $list = @($list | Select-Object -Last $Last) }

$summary = @($list | Group-Object era | ForEach-Object {
        $g = $_.Group
        [pscustomobject]@{
            era = $(if ($_.Name) { $_.Name } else { 'all' }); tasks = $g.Count
            avgNewTokK = [math]::Round(($g | Measure-Object newTokK -Average).Average)
            medNewTokK = ($g | Sort-Object newTokK)[[int][math]::Floor(($g.Count - 1) / 2)].newTokK
            avgActiveMin = [math]::Round(($g | Measure-Object activeMin -Average).Average, 1)
            avgCalls = [math]::Round(($g | Measure-Object calls -Average).Average)
        }
    })

if ($Json) { @{ ok = $true; tasks = $list; summary = $summary } | ConvertTo-Json -Depth 4 -Compress; exit 0 }
$list | Format-Table -AutoSize | Out-String -Width 200
$summary | Format-Table -AutoSize | Out-String -Width 200
if ($Cutoff -and @($summary).Count -lt 2) { "Only one side of $($Cutoff.ToString('yyyy-MM-dd')) has tasks yet." }
