<#
.SYNOPSIS
Passive eval (plan 085): how often real sessions broke the always-on workspace rules, and which guards had to block.

.DESCRIPTION
Reads the Claude session transcripts that the Stop hook recorded in <state>/sessions.jsonl (state = AI_KNOWLEDGE_DIR
or %LOCALAPPDATA%\<kitName>\knowledge), keeps the sessions whose cwd is inside this workspace and whose transcript
changed in the last -Days days, and checks each one against the checks file (default <project>/bench/passive-checks.json,
i.e. ai-project/bench/passive-checks.json here). It never searches the disk. Free: no model, no network.
Examples are masked with Hide-Secret and cut to 200 characters; transcripts are never copied.

.EXAMPLE
pwsh -NoProfile -File ai/tools/bench/Measure-SessionCompliance.ps1 -Days 7
pwsh -NoProfile -File ai/tools/bench/Measure-SessionCompliance.ps1 -Days 7 -Append   # also add a trend row

.OUTPUTS
One compact JSON line: { ok, days, sessions, toolCalls, compliantSessions, complianceRate, checks[], hookBlocks[] }.
-Append adds { at, days, sessions, complianceRate, violations per check, blocks per guard } to
%LOCALAPPDATA%\<kitName>\metrics\compliance.jsonl.
#>
param(
    [int]$Days = 7,
    [string[]]$Transcript,
    [string]$ChecksFile,
    [string]$Registry,
    [int]$Examples = 3,
    [switch]$Append
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BenchCommon.ps1')
. (Join-Path $PSScriptRoot 'PassiveEval.ps1')
. (Join-Path $PSScriptRoot '../../hooks/shell-audit-hook.ps1')   # Hide-Secret

$ws = Get-BenchWorkspace
$kitName = (Get-Content -Raw (Join-Path $ws 'ai/kit.json') | ConvertFrom-Json).kitName
$project = Get-Content -Raw (Join-Path $ws 'ai/project.json') | ConvertFrom-Json
if (-not $ChecksFile) {
    $skillsDir = if ($project.projectSkillsDir) { Split-Path -Parent $project.projectSkillsDir } else { 'ai-project' }
    $ChecksFile = Join-Path $ws "$skillsDir/bench/passive-checks.json"
}
if (-not (Test-Path $ChecksFile)) { Write-BenchJson @{ ok = $false; error = "no checks file: $ChecksFile" }; exit 1 }
$config = Get-Content -Raw $ChecksFile -Encoding utf8 | ConvertFrom-Json

function Get-RecordedTranscripts {
    $stateDir = if ($env:AI_KNOWLEDGE_DIR) { $env:AI_KNOWLEDGE_DIR } else { Join-Path $env:LOCALAPPDATA "$kitName\knowledge" }
    $reg = if ($Registry) { $Registry } else { Join-Path $stateDir 'sessions.jsonl' }
    if (-not (Test-Path $reg)) { return @() }
    $since = (Get-Date).AddDays(-$Days)
    $benchRoot = Join-Path $ws 'worktree\bench'
    $seen = @{}
    foreach ($line in Get-Content $reg -Encoding utf8) {
        try { $d = $line | ConvertFrom-Json -ErrorAction Stop } catch { continue }
        if (-not $d.transcript_path -or $seen.ContainsKey($d.transcript_path)) { continue }
        $cwd = ConvertTo-WindowsPath "$($d.cwd)"
        if (Test-PathOutside $cwd @($ws)) { continue }                      # another workspace
        if (-not (Test-PathOutside $cwd @($benchRoot))) { continue }          # an eval run, not real work
        if (-not (Test-Path -LiteralPath $d.transcript_path)) { continue }
        if ((Get-Item -LiteralPath $d.transcript_path).LastWriteTime -lt $since) { continue }
        $seen[$d.transcript_path] = $true
    }
    return @($seen.Keys)
}

$paths = if ($Transcript) { @($Transcript) } else { Get-RecordedTranscripts }
$sessions = foreach ($p in $paths) {
    try {
        $t = Read-SessionTranscript $p
        [pscustomobject]@{ id = [IO.Path]::GetFileNameWithoutExtension($p); calls = $t.calls; blocks = $t.blocks }
    }
    catch { Write-Warning "skipped ${p}: $_" }
}
$sessions = @($sessions)
$report = Measure-Compliance $sessions $config $ws $Examples { param($t) Hide-Secret $t }
$out = [ordered]@{ ok = $true; days = $Days } + $report

if ($Append) {
    $metrics = Join-Path $env:LOCALAPPDATA "$kitName\metrics"
    New-Item -ItemType Directory -Force $metrics | Out-Null
    $row = [ordered]@{
        at = (Get-Date).ToString('o'); days = $Days; sessions = $report.sessions; complianceRate = $report.complianceRate
        violations = [ordered]@{}; blocks = [ordered]@{}
    }
    foreach ($c in $report.checks) { $row.violations[$c.id] = $c.violations }
    foreach ($b in $report.hookBlocks) { $row.blocks[$b.guard] = $b.count }
    Add-Content (Join-Path $metrics 'compliance.jsonl') ($row | ConvertTo-Json -Compress -Depth 5) -Encoding utf8
}

$out | ConvertTo-Json -Compress -Depth 8
