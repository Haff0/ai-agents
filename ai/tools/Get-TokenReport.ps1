# Plan 082: report the tokens one Claude session used: model calls, input, output, cache read, cache write, the totals
# of each subagent of that session, and the five biggest tool results (a hint of what bloats the context).
#
#   pwsh -NoProfile -File ai/tools/Get-TokenReport.ps1 [-Session <id|path>] [-Json] [-IncludeAudit [-Days 7]]
#
# -Session: a session id or a path to a transcript *.jsonl. Default: the newest transcript of this workspace's folder under
#   %USERPROFILE%\.claude\projects\ (override the root with -ProjectsDir). Subagent transcripts are read from <session>\subagents\.
# -Detail: one row per subagent instead of one row per subagent type.
# -IncludeAudit: also lists the ask-ai / worker / gateway calls of the last -Days days that carry a usage record.
# Read-only. Numbers come from the transcript only; a missing field is 0, never an estimate.
[CmdletBinding()]
param(
    [string]$Session,
    [string]$ProjectsDir,
    [switch]$Json,
    [switch]$IncludeAudit,
    [switch]$Detail,
    [int]$Days = 7,
    [string]$AuditDir
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib\TokenUsage.ps1')

function Resolve-TranscriptPath {
    param([string]$Session, [string]$ProjectsDir)
    if ($Session -and (Test-Path -LiteralPath $Session -PathType Leaf)) { return (Resolve-Path -LiteralPath $Session).Path }
    if (-not $ProjectsDir) { $ProjectsDir = Join-Path $env:USERPROFILE '.claude\projects' }
    $repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
    $folder = Join-Path $ProjectsDir ($repoRoot -replace '[^A-Za-z0-9]', '-')
    if (-not (Test-Path -LiteralPath $folder)) { throw "No Claude project folder for this workspace: $folder" }
    if ($Session) {
        $p = Join-Path $folder ($Session + '.jsonl')
        if (-not (Test-Path -LiteralPath $p)) { throw "Transcript not found: $p" }
        return $p
    }
    $newest = Get-ChildItem -LiteralPath $folder -Filter '*.jsonl' -File | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $newest) { throw "No transcript in $folder" }
    return $newest.FullName
}

function Format-Num { param([long]$N) return $N.ToString('N0', [Globalization.CultureInfo]::InvariantCulture) }

if ($MyInvocation.InvocationName -ne '.') {
    $path = Resolve-TranscriptPath -Session $Session -ProjectsDir $ProjectsDir
    $main = Get-TranscriptUsage -Path $path
    $sessionDir = Join-Path (Split-Path -Parent $path) ([IO.Path]::GetFileNameWithoutExtension($path))
    $subDir = Join-Path $sessionDir 'subagents'
    $subs = @()
    if (Test-Path -LiteralPath $subDir) {
        foreach ($f in Get-ChildItem -LiteralPath $subDir -Filter 'agent-*.jsonl' -File) {
            $u = Get-TranscriptUsage -Path $f.FullName
            $type = $null; $desc = $null
            $metaPath = [IO.Path]::ChangeExtension($f.FullName, '.meta.json')
            if (Test-Path -LiteralPath $metaPath) {
                try { $meta = Get-Content -Raw -LiteralPath $metaPath | ConvertFrom-Json; $type = $meta.agentType; $desc = $meta.description } catch { }
            }
            $subs += [pscustomobject][ordered]@{
                agent = $f.BaseName -replace '^agent-', ''; type = $type; description = $desc
                calls = $u.calls; input = $u.input; output = $u.output; cacheRead = $u.cacheRead; cacheWrite = $u.cacheWrite
            }
        }
    }
    $allResults = @($main.toolResults)
    $top = @($allResults | Sort-Object { $_.chars } -Descending | Select-Object -First 5 | ForEach-Object { [ordered]@{ tool = $_.tool; chars = $_.chars } })
    $subTotal = [ordered]@{
        count = $subs.Count; calls = [long]($subs | Measure-Object calls -Sum).Sum; input = [long]($subs | Measure-Object input -Sum).Sum
        output = [long]($subs | Measure-Object output -Sum).Sum; cacheRead = [long]($subs | Measure-Object cacheRead -Sum).Sum
        cacheWrite = [long]($subs | Measure-Object cacheWrite -Sum).Sum
    }
    $auditRows = @()
    $keepJson = [bool]$Json; $keepDays = $Days; $keepAudit = $AuditDir; $keepDetail = [bool]$Detail   # the dot-sourced report script redeclares parameters
    if ($IncludeAudit) {
        . (Join-Path $PSScriptRoot 'Get-AiUsageReport.ps1')
        . (Join-Path $PSScriptRoot '..\hooks\shell-audit-hook.ps1')
        $dir = if ($keepAudit) { $keepAudit } else { Get-AuditDir }
        if (Test-Path -LiteralPath $dir) { $auditRows = @(Get-UsageRows -Dir $dir -Days $keepDays -Target '' | Where-Object { $_.withUsage -gt 0 }) }
    }
    $report = [ordered]@{
        transcript = $path
        main       = [ordered]@{ calls = $main.calls; input = $main.input; output = $main.output; cacheRead = $main.cacheRead; cacheWrite = $main.cacheWrite; models = $main.models }
        subagents  = $subs
        subagentTotal = $subTotal
        topToolResults = $top
        audit      = $auditRows
    }
    if ($keepJson) { $report | ConvertTo-Json -Depth 6; exit 0 }

    $rows = @([pscustomobject][ordered]@{ scope = 'main'; calls = $main.calls; input = $main.input; output = $main.output; cacheRead = $main.cacheRead; cacheWrite = $main.cacheWrite })
    if ($subs.Count) { $rows += [pscustomobject][ordered]@{ scope = "subagents ($($subs.Count))"; calls = $subTotal.calls; input = $subTotal.input; output = $subTotal.output; cacheRead = $subTotal.cacheRead; cacheWrite = $subTotal.cacheWrite } }
    if ($keepDetail) {
        foreach ($s in $subs) {
            $label = if ($s.type) { "  $($s.type) $($s.agent.Substring(0, [Math]::Min(6, $s.agent.Length)))" } else { "  $($s.agent)" }
            $rows += [pscustomobject][ordered]@{ scope = $label; calls = $s.calls; input = $s.input; output = $s.output; cacheRead = $s.cacheRead; cacheWrite = $s.cacheWrite }
        }
    }
    else {
        foreach ($g in ($subs | Group-Object { if ($_.type) { $_.type } else { 'unknown' } })) {
            $rows += [pscustomobject][ordered]@{
                scope = "  $($g.Name) x$($g.Count)"; calls = [long]($g.Group | Measure-Object calls -Sum).Sum; input = [long]($g.Group | Measure-Object input -Sum).Sum
                output = [long]($g.Group | Measure-Object output -Sum).Sum; cacheRead = [long]($g.Group | Measure-Object cacheRead -Sum).Sum; cacheWrite = [long]($g.Group | Measure-Object cacheWrite -Sum).Sum
            }
        }
    }
    Write-Output "Session $([IO.Path]::GetFileNameWithoutExtension($path))"
    Write-Output ('{0,-30} {1,6} {2,12} {3,10} {4,14} {5,12}' -f 'scope', 'calls', 'input', 'output', 'cache_read', 'cache_write')
    foreach ($r in $rows) {
        Write-Output ('{0,-30} {1,6} {2,12} {3,10} {4,14} {5,12}' -f $r.scope, $r.calls, (Format-Num $r.input), (Format-Num $r.output), (Format-Num $r.cacheRead), (Format-Num $r.cacheWrite))
    }
    Write-Output ('Top tool results (chars): ' + $(if ($top.Count) { ($top | ForEach-Object { "$($_.tool) $(Format-Num $_.chars)" }) -join '; ' } else { 'none' }))
    foreach ($a in $auditRows) { Write-Output ("audit {0}/{1}: {2} call(s), {3} tokens with usage" -f $a.target, $a.via, $a.calls, (Format-Num $a.tokens)) }
}
