<#
.SYNOPSIS
  Appends a correction record to <lessons-dir>/corrections.log.md (append-only), numbering it automatically.
.DESCRIPTION
  Block format (same as the existing entries):
    ## COR-YYYYMMDD-NNN / - Status: recorded; occurrence: N; severity: S. / - Scope / - User correction /
    - Agent error / - Impact / - Corrective action [/ - Recurrence of: COR-...]
  NNN = next free number for today. With -RecurrenceOf the occurrence count is the highest count seen for that
  COR plus one. Never edits old records. Refuses text that looks like a secret. Creates the log when it is missing.
  A git-ignored log stays local: there is nothing to publish.
.EXAMPLE
  pwsh ai/tools/Add-Correction.ps1 -Scope "workspace git" -UserCorrection "..." -AgentError "..." -Impact "..." -Corrective "..." -Severity low
#>
param(
    [Parameter(Mandatory)][string]$Scope,
    [Parameter(Mandatory)][string]$UserCorrection,
    [Parameter(Mandatory)][string]$AgentError,
    [Parameter(Mandatory)][string]$Impact,
    [Parameter(Mandatory)][string]$Corrective,
    [ValidateSet('low', 'medium', 'high')][string]$Severity = 'low',
    [string]$RecurrenceOf,
    [string]$Root
)
. (Join-Path $PSScriptRoot 'lib/Common.ps1')

$Root = Get-RepoRoot $Root
$cfg = Get-ProjectConfig $Root
$file = Join-Path $Root "$($cfg.paths.lessonsDir)/corrections.log.md"
$all = "$Scope $UserCorrection $AgentError $Impact $Corrective"
if ($all -match '(?i)(password|passwd|secret|token|api[_-]?key|bearer)\s*[:=]\s*\S{6,}' -or $all -match '(sk-[A-Za-z0-9]{16,}|ghp_[A-Za-z0-9]{20,}|AKIA[0-9A-Z]{16})') {
    throw 'Text looks like it contains a credential; lessons must not hold secrets. Remove it and retry.'
}
foreach ($v in @($Scope, $UserCorrection, $AgentError, $Impact, $Corrective)) { if ($v -match '[\r\n]') { throw 'Each field must be a single line.' } }

# The log is usually git-ignored (local to one machine), so a new machine starts without it.
if (-not (Test-Path -LiteralPath $file)) {
    [void](New-Item -ItemType Directory -Force -Path (Split-Path -Parent $file))
    Write-TextFile -Path $file -Text "# Correction and event log (append-only, see README.md)`n"
}
$text = Read-TextFile $file
$nl = Get-Newline $text
$date = (Get-Date).ToString('yyyyMMdd')
$nums = @([regex]::Matches($text, "(?m)^## COR-$date-(\d{3})") | ForEach-Object { [int]$_.Groups[1].Value })
$next = if ($nums.Count -gt 0) { ($nums | Measure-Object -Maximum).Maximum + 1 } else { 1 }
$id = 'COR-{0}-{1:000}' -f $date, $next

$occ = 1
if ($RecurrenceOf) {
    if ($text -notmatch "(?m)^## $([regex]::Escape($RecurrenceOf))\b") { throw "Unknown correction id $RecurrenceOf" }
    $seen = @([regex]::Matches($text, "(?ms)^## COR-\d{8}-\d{3}.*?(?=^## COR-|\z)") | Where-Object { $_.Value -match [regex]::Escape($RecurrenceOf) } |
        ForEach-Object { if ($_.Value -match 'occurrence:\s*(\d+)') { [int]$Matches[1] } else { 1 } })
    $occ = [int](($seen | Measure-Object -Maximum).Maximum) + 1
}

$block = @("## $id", "- Status: recorded; occurrence: $occ; severity: $Severity.", "- Scope: $Scope", "- User correction: $UserCorrection",
    "- Agent error: $AgentError", "- Impact: $Impact", "- Corrective action: $Corrective")
if ($RecurrenceOf) { $block += "- Recurrence of: $RecurrenceOf" }
Write-TextFile -Path $file -Text ($text.TrimEnd() + $nl + $nl + ($block -join $nl) + $nl)
[pscustomobject]@{ id = $id; occurrence = $occ; file = $file } | ConvertTo-Json -Compress
