# Plan 067: report what the AIs called through ask-ai.ps1 cost and how they behaved, per target name, from the audit files.
#
#   pwsh -NoProfile -File ai/tools/Get-AiUsageReport.ps1 [-Days 7] [-Target codex] [-Json]
#
# Read-only. Only calls that really started a process are counted. Tokens and cost appear only for adapters that report them
# (claude-json, codex-text); the column `withUsage` says for how many calls. Cost is what the API would charge, a relative
# measure for a subscription account. Other scripts that run an AI (Invoke-AiWorker.ps1) do not write these records yet.
[CmdletBinding()]
param(
    [int]$Days = 7,
    [string]$Target,
    [string]$AuditDir,
    [switch]$Json
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\hooks\shell-audit-hook.ps1')   # Get-AuditDir

function Get-Percentile {
    param([double[]]$Values, [double]$P)
    if ($Values.Count -eq 0) { return $null }
    $sorted = $Values | Sort-Object
    $idx = [Math]::Min($sorted.Count - 1, [Math]::Max(0, [int][Math]::Ceiling($P * $sorted.Count) - 1))
    return $sorted[$idx]
}

function Get-UsageRows {
    param([string]$Dir, [int]$Days, [string]$Target)
    $since = (Get-Date).Date.AddDays(-($Days - 1))
    $records = foreach ($file in Get-ChildItem -LiteralPath $Dir -Filter '*.jsonl' -ErrorAction SilentlyContinue) {
        [datetime]$date = [datetime]::MinValue
        if (-not [datetime]::TryParseExact($file.BaseName, 'yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::None, [ref]$date) -or $date -lt $since) { continue }
        foreach ($line in [IO.File]::ReadLines($file.FullName)) {
            if ($line -notlike '*"cross-ai-call"*') { continue }
            try { $r = $line | ConvertFrom-Json } catch { continue }
            if ($r.type -eq 'cross-ai-call' -and $r.launched -and (-not $Target -or $r.target -eq $Target)) { $r }
        }
    }
    foreach ($group in @($records) | Group-Object target) {
        $calls = @($group.Group)
        $ok = @($calls | Where-Object ok)
        $ms = [double[]]@($calls | ForEach-Object { [double]$_.durationMs })
        $withUsage = @($calls | Where-Object { $_.usage -and $null -ne $_.usage.totalTokens })
        $tokens = [long]0; foreach ($c in $withUsage) { $tokens += [long]$c.usage.totalTokens }
        $cost = [double]0; $withCost = 0
        foreach ($c in $calls) { if ($c.usage -and $null -ne $c.usage.costUsd) { $cost += [double]$c.usage.costUsd; $withCost++ } }
        [pscustomobject][ordered]@{
            target        = $group.Name
            calls         = $calls.Count
            okPercent     = [Math]::Round(100.0 * $ok.Count / $calls.Count, 0)
            medianSec     = [Math]::Round((Get-Percentile $ms 0.5) / 1000, 1)
            p90Sec        = [Math]::Round((Get-Percentile $ms 0.9) / 1000, 1)
            withUsage     = $withUsage.Count
            tokens        = $tokens
            tokensPerCall = $(if ($withUsage.Count) { [long][Math]::Round($tokens / $withUsage.Count) } else { $null })
            costUsd       = $(if ($withCost) { [Math]::Round($cost, 3) } else { $null })
            costPerCall   = $(if ($withCost) { [Math]::Round($cost / $withCost, 4) } else { $null })
        }
    }
}

if ($MyInvocation.InvocationName -ne '.') {
    if (-not $AuditDir) { $AuditDir = Get-AuditDir }
    if (-not (Test-Path -LiteralPath $AuditDir)) { Write-Output "No audit directory yet: $AuditDir"; exit 0 }
    $rows = @(Get-UsageRows -Dir $AuditDir -Days $Days -Target $Target | Sort-Object target)
    if ($Json) { $rows | ConvertTo-Json -Depth 4; exit 0 }
    if ($rows.Count -eq 0) { Write-Output "No cross-ai calls in the last $Days day(s) in $AuditDir"; exit 0 }
    Write-Output "AI usage through ask-ai.ps1, last $Days day(s) ($AuditDir)"
    $rows | Format-Table -AutoSize | Out-String -Width 200 | Write-Output
}
