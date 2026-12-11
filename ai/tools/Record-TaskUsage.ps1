# Appends one usage row for a task milestone to %LOCALAPPDATA%/AiKit/metrics/task-usage.jsonl: the Claude session's
# token totals (main + subagents) and its wall and active minutes so far. Finish-Task.ps1 starts it as a separate
# hidden process and does not wait for it, so the main flow never slows down; it can also be run by hand.
#
#   pwsh -NoProfile -File ai/tools/Record-TaskUsage.ps1 -Source jira -Id abc-123 [-Repo <repo>] [-Session <id>] [-Status <text>]
#
# Get-TaskUsageReport.ps1 turns the rows into per-task numbers (work between two rows of a session goes to the later
# row's task). Read-only on the transcript; errors go to task-usage.errors.log next to the data file, never to the caller.

param(
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$Id,
    [string]$Repo,
    [string]$Session = $env:CLAUDE_CODE_SESSION_ID,
    [string]$Status,
    [int]$IdleGapMinutes = 5
)

$ErrorActionPreference = 'Stop'
$dataDir = Join-Path $env:LOCALAPPDATA 'AiKit/metrics'
New-Item -ItemType Directory -Force $dataDir | Out-Null
$dataFile = Join-Path $dataDir 'task-usage.jsonl'

function Get-SessionMinutes {
    param([string]$Transcript)
    $first = $null; $prev = $null; $active = 0.0
    foreach ($line in [IO.File]::ReadLines($Transcript)) {
        if ($line -notmatch '"timestamp":"([^"]+)"') { continue }
        $t = [datetime]::Parse($Matches[1], [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind)
        if (-not $first) { $first = $t }
        if ($prev) {
            $gap = ($t - $prev).TotalMinutes
            if ($gap -gt 0 -and $gap -le $IdleGapMinutes) { $active += $gap }
        }
        $prev = $t
    }
    if (-not $first) { return @{ wall = 0; active = 0 } }
    return @{ wall = [math]::Round(($prev - $first).TotalMinutes, 1); active = [math]::Round($active, 1) }
}

function Add-Row {
    param([string]$Json)
    for ($i = 0; $i -lt 20; $i++) {
        try { [IO.File]::AppendAllText($dataFile, $Json + [Environment]::NewLine); return }
        catch [IO.IOException] { Start-Sleep -Milliseconds 250 }
    }
    throw "could not write $dataFile"
}

try {
    if (-not $Session) { throw 'no session id (CLAUDE_CODE_SESSION_ID is not set and -Session was not given)' }
    $report = & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'Get-TokenReport.ps1') -Session $Session -Json | Out-String | ConvertFrom-Json
    $m = $report.main; $s = $report.subagentTotal
    $minutes = Get-SessionMinutes $report.transcript
    $row = [ordered]@{
        at = (Get-Date).ToString('o'); source = $Source; id = $Id.ToLowerInvariant(); repo = $Repo; session = $Session; status = $Status
        calls = [long]$m.calls + [long]$s.calls
        input = [long]$m.input + [long]$s.input
        output = [long]$m.output + [long]$s.output
        cacheRead = [long]$m.cacheRead + [long]$s.cacheRead
        cacheWrite = [long]$m.cacheWrite + [long]$s.cacheWrite
        subagents = [int]$s.count
        wallMinutes = $minutes.wall
        activeMinutes = $minutes.active
    }
    Add-Row ($row | ConvertTo-Json -Compress)
}
catch {
    $msg = "$((Get-Date).ToString('o')) $Source/$Id session=$Session : $($_.Exception.Message)"
    try { [IO.File]::AppendAllText((Join-Path $dataDir 'task-usage.errors.log'), $msg + [Environment]::NewLine) } catch { }
    exit 1
}
