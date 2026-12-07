<#
.SYNOPSIS
Manual retention sweep for the AI runs folder (Plan 083 Phase 10).

.DESCRIPTION
Rotates each activity.jsonl larger than -MaxActivityMb to activity.<yyyyMMddHHmmss>.jsonl.gz and keeps only the
last -KeepLines lines in activity.jsonl. Prunes _session and _session-<date> folders whose last write (or state.json
updatedAt, whichever is newer) is older than -Days. With -IncludeCompletedTasks, task runs with status done or
abandoned are pruned too under the same age rule. A run whose status is running or whose needsDecision.required is
true is never touched. The rules match RunRetentionService.cs (the dashboard's background sweep).

.OUTPUTS
One compact JSON line: { ok, dryRun, rotated, pruned, bytesFreed }. With -DryRun nothing is changed; rotated and
pruned count what would happen, and bytesFreed is only the prune size (rotation reports 0).
#>
param(
    [int]$Days = 14,
    [double]$MaxActivityMb = 10,
    [int]$KeepLines = 500,
    [string]$RunsDir = '',
    [switch]$IncludeCompletedTasks,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$libPath = Join-Path $PSScriptRoot 'lib\RunState.ps1'
. $libPath
Add-Type -AssemblyName System.IO.Compression -ErrorAction SilentlyContinue

$script:SessionRunPattern = '^_session($|-)'
$script:CompletedStatuses = @('done', 'abandoned')
$script:Utf8 = New-Object System.Text.UTF8Encoding($false)

function Get-RunInfo {
    param([string]$RunDir)
    $info = [pscustomobject]@{ Id = (Split-Path -Leaf $RunDir); IsReparsePoint = $false; Status = ''; IsProtected = $false; LastTouchedUtc = $null }
    $item = Get-Item -LiteralPath $RunDir
    $info.IsReparsePoint = (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0)
    $info.LastTouchedUtc = $item.LastWriteTimeUtc
    $statePath = Join-Path $RunDir 'state.json'
    if (-not (Test-Path -LiteralPath $statePath -PathType Leaf)) { return $info }
    try { $state = [IO.File]::ReadAllText($statePath, $script:Utf8) | ConvertFrom-Json }
    catch { return $info }
    if ($null -eq $state) { return $info }
    $info.Status = [string]$state.status
    $needsDecision = [bool]($state.needsDecision -and $state.needsDecision.required -eq $true)
    $info.IsProtected = (($info.Status -eq 'running') -or $needsDecision)
    if ($state.updatedAt) {
        $updated = [DateTimeOffset]::Parse([string]$state.updatedAt, [Globalization.CultureInfo]::InvariantCulture).UtcDateTime
        if ($updated -gt $info.LastTouchedUtc) { $info.LastTouchedUtc = $updated }
    }
    return $info
}

function Test-RunPruneCandidate {
    param($Run, [DateTime]$CutoffUtc, [bool]$IncludeCompleted)
    if ($Run.IsReparsePoint -or $Run.IsProtected) { return $false }
    if ($Run.LastTouchedUtc -gt $CutoffUtc) { return $false }
    if ($Run.Id -match $script:SessionRunPattern) { return $true }
    return ($IncludeCompleted -and ($script:CompletedStatuses -contains $Run.Status))
}

function Get-DirectoryBytes {
    param([string]$Path)
    $sum = (Get-ChildItem -LiteralPath $Path -Recurse -File -Force | Measure-Object -Property Length -Sum).Sum
    if ($null -eq $sum) { return [long]0 }
    return [long]$sum
}

# Returns the bytes freed (0 with -Preview), or $null when the run was not pruned.
function Invoke-StaleRunPrune {
    param([string]$RunDir, [DateTime]$CutoffUtc, [bool]$IncludeCompleted, [bool]$Preview)
    $run = Get-RunInfo -RunDir $RunDir
    if (-not (Test-RunPruneCandidate -Run $run -CutoffUtc $CutoffUtc -IncludeCompleted $IncludeCompleted)) { return $null }
    $bytes = Get-DirectoryBytes -Path $RunDir
    if ($Preview) { return $bytes }
    Remove-Item -LiteralPath $RunDir -Recurse -Force
    return $bytes
}

function Compress-ActivityFile {
    param([string]$Source, [string]$Target)
    $inStream = [IO.File]::OpenRead($Source)
    try {
        $outStream = [IO.FileStream]::new($Target, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try {
            $gzip = [IO.Compression.GZipStream]::new($outStream, [IO.Compression.CompressionLevel]::Optimal)
            try { $inStream.CopyTo($gzip) }
            finally { $gzip.Dispose() }
        }
        finally { $outStream.Dispose() }
    }
    finally { $inStream.Dispose() }
}

function Write-ActivityTail {
    param([string]$Path, [int]$Keep)
    $lines = @([IO.File]::ReadAllLines($Path, $script:Utf8) | Where-Object { $_.Length -gt 0 })
    $kept = @($lines | Select-Object -Last $Keep)
    $content = ''
    if ($kept.Count -gt 0) { $content = (($kept -join "`n") + "`n") }
    $tempPath = $Path + '.tmp.' + [guid]::NewGuid().ToString('N').Substring(0, 8)
    [IO.File]::WriteAllText($tempPath, $content, $script:Utf8)
    [IO.File]::Replace($tempPath, $Path, $null)
}

# Caller must hold the run lock. Returns the net bytes freed on disk.
function Invoke-LockedActivityRotation {
    param([string]$RunDir, [string]$ActivityPath, [int]$Keep)
    $originalBytes = (Get-Item -LiteralPath $ActivityPath).Length
    $stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMddHHmmss')
    $archivePath = Join-Path $RunDir ('activity.' + $stamp + '.jsonl.gz')
    Compress-ActivityFile -Source $ActivityPath -Target $archivePath
    Write-ActivityTail -Path $ActivityPath -Keep $Keep
    $archiveBytes = (Get-Item -LiteralPath $archivePath).Length
    $keptBytes = (Get-Item -LiteralPath $ActivityPath).Length
    return [long]($originalBytes - $archiveBytes - $keptBytes)
}

# Returns the net bytes freed (0 with -Preview), or $null when the run was not rotated.
function Invoke-ActivityRotation {
    param([string]$RunDir, [long]$MaxBytes, [int]$Keep, [bool]$Preview)
    $activityPath = Join-Path $RunDir 'activity.jsonl'
    if (-not (Test-Path -LiteralPath $activityPath -PathType Leaf)) { return $null }
    if ((Get-Item -LiteralPath $activityPath).Length -le $MaxBytes) { return $null }
    if ($Preview) { return [long]0 }
    $lock = Enter-AiRunLock -RunId (Split-Path -Leaf $RunDir)
    try {
        if (-not $lock.Held) { return $null }
        return Invoke-LockedActivityRotation -RunDir $RunDir -ActivityPath $activityPath -Keep $Keep
    }
    finally { Exit-AiRunLock $lock }
}

function Invoke-RunRetentionSweep {
    param([string]$Root, [int]$Days, [long]$MaxBytes, [int]$Keep, [bool]$IncludeCompleted, [bool]$Preview)
    $totals = [pscustomobject]@{ rotated = 0; pruned = 0; bytesFreed = [long]0 }
    if (-not (Test-Path -LiteralPath $Root -PathType Container)) { return $totals }
    $cutoffUtc = (Get-Date).ToUniversalTime().AddDays(-$Days)
    $runDirs = @(Get-ChildItem -LiteralPath $Root -Directory)
    foreach ($runDir in $runDirs) {
        try {
            $prunedBytes = Invoke-StaleRunPrune -RunDir $runDir.FullName -CutoffUtc $cutoffUtc -IncludeCompleted $IncludeCompleted -Preview $Preview
            if ($null -ne $prunedBytes) { $totals.pruned++; $totals.bytesFreed += $prunedBytes; continue }
            $rotatedBytes = Invoke-ActivityRotation -RunDir $runDir.FullName -MaxBytes $MaxBytes -Keep $Keep -Preview $Preview
            if ($null -ne $rotatedBytes) { $totals.rotated++; $totals.bytesFreed += $rotatedBytes }
        }
        catch {
            # One locked or unreadable run must not stop the sweep; run the script again later to retry it.
            continue
        }
    }
    return $totals
}

try {
    $root = if ($RunsDir) { $RunsDir } else { Get-AiRunsRoot }
    $maxBytes = [long]($MaxActivityMb * 1MB)
    $totals = Invoke-RunRetentionSweep -Root $root -Days $Days -MaxBytes $maxBytes -Keep $KeepLines -IncludeCompleted ([bool]$IncludeCompletedTasks) -Preview ([bool]$DryRun)
    $summary = [pscustomobject]@{ ok = $true; dryRun = [bool]$DryRun; rotated = $totals.rotated; pruned = $totals.pruned; bytesFreed = $totals.bytesFreed }
}
catch {
    $summary = [pscustomobject]@{ ok = $false; dryRun = [bool]$DryRun; rotated = 0; pruned = 0; bytesFreed = [long]0; error = $_.Exception.Message }
}
$summary | ConvertTo-Json -Compress
