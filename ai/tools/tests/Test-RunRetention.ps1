<#
.SYNOPSIS
Checks Prune-AiRuns.ps1 on a temporary runs folder: rotation, -DryRun, session pruning and safety guards.
Run by hand only; it writes nothing outside a temp folder and deletes that folder at the end.
#>
$ErrorActionPreference = 'Stop'
$pruneScript = Join-Path $PSScriptRoot '..\Prune-AiRuns.ps1'
$utf8 = New-Object System.Text.UTF8Encoding($false)
$failures = New-Object System.Collections.Generic.List[string]
$root = Join-Path ([IO.Path]::GetTempPath()) ('run-retention-' + [guid]::NewGuid().ToString('N'))
$oldUtc = [DateTime]::SpecifyKind([DateTime]'2026-01-01T00:00:00', [DateTimeKind]::Utc)

function Assert-Check {
    param([bool]$Condition, [string]$Name)
    if (-not $Condition) { $script:failures.Add($Name) }
}

function New-RunFixture {
    param([string]$RunDir, [string]$StateJson, [DateTime]$LastWriteUtc)
    New-Item -ItemType Directory -Force -Path $RunDir | Out-Null
    if ($StateJson) { [IO.File]::WriteAllText((Join-Path $RunDir 'state.json'), $StateJson, $script:utf8) }
    (Get-Item -LiteralPath $RunDir).LastWriteTimeUtc = $LastWriteUtc
}

function Get-FileLines {
    param([string]$Path)
    return @([IO.File]::ReadAllLines($Path, $script:utf8))
}

function Read-GzipLines {
    param([string]$Path)
    $fileStream = [IO.File]::OpenRead($Path)
    try {
        $gzip = [IO.Compression.GZipStream]::new($fileStream, [IO.Compression.CompressionMode]::Decompress)
        $reader = [IO.StreamReader]::new($gzip, $script:utf8)
        try { return @($reader.ReadToEnd() -split "`n" | Where-Object { $_ }) }
        finally { $reader.Dispose(); $gzip.Dispose() }
    }
    finally { $fileStream.Dispose() }
}

try {
    New-Item -ItemType Directory -Force -Path $root | Out-Null

    # (a) oversized activity.jsonl in a task run
    $taskDir = Join-Path $root 'ys-100'
    New-Item -ItemType Directory -Force -Path $taskDir | Out-Null
    $activityPath = Join-Path $taskDir 'activity.jsonl'
    $lines = 1..1200 | ForEach-Object { '{"n":' + $_ + ',"tool":"read"}' }
    [IO.File]::WriteAllText($activityPath, (($lines -join "`n") + "`n"), $utf8)

    # (b) stale session folder, (c) protected task runs with old timestamps
    $sessionDir = Join-Path $root '_session-2026-01-01'
    New-RunFixture -RunDir $sessionDir -StateJson '{"status":"done","updatedAt":"2026-01-01T00:00:00Z"}' -LastWriteUtc $oldUtc
    $runningDir = Join-Path $root 'ys-123'
    $runningState = '{"status":"running","needsDecision":{"required":false}}'
    New-RunFixture -RunDir $runningDir -StateJson $runningState -LastWriteUtc $oldUtc
    $decisionDir = Join-Path $root 'ys-456'
    New-RunFixture -RunDir $decisionDir -StateJson '{"status":"done","needsDecision":{"required":true}}' -LastWriteUtc $oldUtc

    # -DryRun must change nothing
    $dry = & $pruneScript -RunsDir $root -MaxActivityMb 0.002 -IncludeCompletedTasks -DryRun | ConvertFrom-Json
    Assert-Check ($dry.ok -and $dry.dryRun -and $dry.rotated -eq 1 -and $dry.pruned -eq 1) 'dry run reports one rotation and one prune'
    Assert-Check ((Get-FileLines $activityPath).Count -eq 1200) 'dry run leaves activity.jsonl at 1200 lines'
    Assert-Check (@(Get-ChildItem -LiteralPath $taskDir -Filter 'activity.*.jsonl.gz').Count -eq 0) 'dry run creates no archive'
    Assert-Check (Test-Path -LiteralPath $sessionDir) 'dry run keeps the stale session folder'

    # real run
    $real = & $pruneScript -RunsDir $root -MaxActivityMb 0.002 -IncludeCompletedTasks | ConvertFrom-Json
    Assert-Check ($real.ok -and -not $real.dryRun -and $real.rotated -eq 1 -and $real.pruned -eq 1) 'real run reports one rotation and one prune'

    $archives = @(Get-ChildItem -LiteralPath $taskDir -Filter 'activity.*.jsonl.gz')
    Assert-Check ($archives.Count -eq 1) 'real run writes one .jsonl.gz archive'
    $kept = Get-FileLines $activityPath
    Assert-Check ($kept.Count -eq 500) 'activity.jsonl keeps exactly 500 lines'
    Assert-Check ($kept[0] -like '*"n":701,*' -and $kept[-1] -like '*"n":1200,*') 'activity.jsonl keeps the last 500 lines in order'
    if ($archives.Count -eq 1) {
        $archived = Read-GzipLines $archives[0].FullName
        Assert-Check ($archived.Count -eq 1200) 'archive holds all 1200 original lines'
    }

    Assert-Check (-not (Test-Path -LiteralPath $sessionDir)) 'stale _session-2026-01-01 is pruned'
    Assert-Check ((Get-Content -LiteralPath (Join-Path $runningDir 'state.json') -Raw) -eq $runningState) 'running task run is untouched'
    Assert-Check (Test-Path -LiteralPath $runningDir) 'running task run folder still exists'
    Assert-Check (Test-Path -LiteralPath $decisionDir) 'needsDecision task run folder still exists'
}
finally {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}

if ($failures.Count -gt 0) {
    $failures | ForEach-Object { Write-Output ('FAIL: ' + $_) }
    exit 1
}
Write-Output 'All run retention checks passed.'
