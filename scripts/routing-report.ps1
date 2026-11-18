<#
.SYNOPSIS
  Complexity Router calibration report (documentation/plans/002, phase 4).

.DESCRIPTION
  Reads GET /api/routing/report (built from the RoutingDecisionLogs table) and prints:
  escalation rate, triage-wrong ("under-triage") rate, success rate per tier, triage cost vs run cost.
  Use -InputFile to render a report that was saved earlier (for example scripts/samples/routing-report.sample.json)
  without calling the API.

  Definitions
    episode       one execution of a work request: the first run plus its optional escalated run
    under-triage  first run failed but the run at a higher tier succeeded (estimate of a too-low tier)
    cost ratio    mean routing time / mean run time per episode (time proxy until plan 007 adds tokens/USD); target < 5%

.PARAMETER Url
  API base URL. Default: $env:AITASK_URL.
.PARAMETER ApiKey
  API key with scope work:read. Default: $env:AITASK_API_KEY (sent in the X-Api-Key header, never in the URL).
.PARAMETER Days
  Look-back window in days (1..365).
.PARAMETER InputFile
  Render this JSON report instead of calling the API.
.PARAMETER Json
  Print the raw JSON instead of tables.

.EXAMPLE
  ./scripts/routing-report.ps1 -Url http://localhost:5000 -Days 14
.EXAMPLE
  ./scripts/routing-report.ps1 -InputFile ./scripts/samples/routing-report.sample.json
#>
param(
    [string]$Url = $env:AITASK_URL,
    [string]$ApiKey = $env:AITASK_API_KEY,
    [ValidateRange(1, 365)][int]$Days = 30,
    [string]$InputFile = "",
    [switch]$Json
)

$ErrorActionPreference = "Stop"

if ($InputFile) {
    $report = Get-Content -LiteralPath $InputFile -Raw -Encoding UTF8 | ConvertFrom-Json
}
else {
    if (-not $Url) { throw "Missing API url: set AITASK_URL or pass -Url (or use -InputFile)." }
    $headers = @{}
    if ($ApiKey) { $headers["X-Api-Key"] = $ApiKey }
    $uri = "{0}/api/routing/report?days={1}" -f $Url.TrimEnd('/'), $Days
    $report = Invoke-RestMethod -Method Get -Uri $uri -Headers $headers
}

if ($Json) {
    $report | ConvertTo-Json -Depth 8
    return
}

function Format-Percent([double]$value) { "{0:P1}" -f $value }

Write-Host ("Routing report  generated {0}  since {1}" -f $report.generatedUtc, $report.sinceUtc)
Write-Host ("Finished runs: {0}   episodes: {1}   pending runs: {2}   cancelled runs: {3}" -f $report.runs, $report.episodes, $report.pendingRuns, $report.cancelledRuns)
Write-Host ""
Write-Host ("Escalated episodes : {0} ({1})" -f $report.escalatedEpisodes, (Format-Percent $report.escalationRate))
Write-Host ("Recovered by escalation (triage-wrong estimate): {0} ({1})" -f $report.recoveredByEscalation, (Format-Percent $report.underTriageRate))
Write-Host ("Unresolved (failed after retry or not retryable): {0}" -f $report.unresolved)
Write-Host ""

$t = $report.triage
$meanConfidence = if ($null -ne $t.meanConfidence) { "{0:N2}" -f $t.meanConfidence } else { "n/a" }
$verdict = if ($t.costWithinTarget) { "OK" } else { "OVER TARGET" }
Write-Host ("Triage: parse failures {0}/{1} ({2}), mean confidence {3}" -f $t.parseFailures, $t.episodes, (Format-Percent $t.parseFailureRate), $meanConfidence)
if ($t.costBasis -eq 'usd') {
  if ($t.costMeasured) {
    Write-Host ("Triage cost: {0} USD / {1} USD = {2} (target < {3}) -> {4}" -f $t.triageCostUsd, $t.runCostUsd, (Format-Percent $t.costRatio), (Format-Percent $t.costTarget), $verdict)
  } else { Write-Host "Triage cost: not enough priced CLI usage to measure USD ratio." }
} elseif ($t.costBasis -eq 'usd-truncated') {
  Write-Host "Triage cost: report truncated; narrow the date range before assessing the target."
} else {
  Write-Host ("Legacy duration estimate: {0:N0} ms routing / {1:N0} ms run = {2}; not a USD measurement." -f $t.meanRoutingMs, $t.meanRunMs, (Format-Percent $t.costRatio))
}
Write-Host ""

Write-Host "By first-decision source"
$report.bySource | Select-Object source, episodes, succeeded, escalated, recoveredByEscalation, unresolved,
    @{ Name = "underTriageRate"; Expression = { Format-Percent $_.underTriageRate } } | Format-Table -AutoSize | Out-String | Write-Host

Write-Host "By tier (finished runs)"
$report.byTier | Select-Object tier, runs, succeeded, failed,
    @{ Name = "successRate"; Expression = { Format-Percent $_.successRate } } | Format-Table -AutoSize | Out-String | Write-Host

if ($report.underTriagedCases -and @($report.underTriagedCases).Count -gt 0) {
    Write-Host "Triage-wrong candidates (review these to adjust the triage prompt / hard rules)"
    $report.underTriagedCases | Select-Object workRequestId, firstTier, finalTier, firstSource, firstFailureKind, triageComplexity, triageConfidence |
        Format-Table -AutoSize | Out-String | Write-Host
}
