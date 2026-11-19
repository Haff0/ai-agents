<#
.SYNOPSIS
  Scaffolds <plans-dir>/<group>/NNN-slug/overview.md from the overview template, adds the plan-header backlink and
  the catalog row in <plans-dir>/overviews/README.md.
.DESCRIPTION
  Does only the mechanical part of the plan-customer-overview skill. The AI still writes the prose (the template's
  guidance comments stay in place) and logs the docs-author playbook review. Idempotent: never overwrites an existing
  overview.md; adds a missing backlink/catalog row only if absent.
  After writing the prose run:  pwsh ai/tools/Test-LogLinks.ps1 -Path <plan folder>
.EXAMPLE
  pwsh ai/tools/New-PlanOverview.ps1 -Plan 071 -Capability "Nhận biết thêm lệnh AI cần chú ý"
#>
param(
    [Parameter(Mandatory)][string]$Plan,
    [Parameter(Mandatory)][string]$Capability,
    [string]$Root
)
. (Join-Path $PSScriptRoot 'lib/Common.ps1')

$Root = Get-RepoRoot $Root
$cfg = Get-ProjectConfig $Root
$plansDir = Join-Path $Root $cfg.paths.plansDir

$planFile = $null; $group = $null; $id = $null
foreach ($g in 'done-verified', 'done-unverified', 'not-done') {
    $base = Join-Path $plansDir $g
    if (-not (Test-Path -LiteralPath $base)) { continue }
    foreach ($d in Get-ChildItem -LiteralPath $base -Directory) {
        if ($d.Name -eq $Plan -or ($Plan -match '^\d{3}$' -and $d.Name -like "$Plan-*")) {
            $f = Join-Path $d.FullName "$($d.Name).md"
            if (Test-Path -LiteralPath $f) { $planFile = $f; $group = $g; $id = $d.Name }
        }
    }
}
if (-not $planFile) { throw "Plan '$Plan' not found under $($cfg.paths.plansDir)." }
$num = $id.Substring(0, 3)
$folder = Split-Path -Parent $planFile
$overview = Join-Path $folder 'overview.md'
$actions = @()

if (-not (Test-Path -LiteralPath $overview)) {
    $tpl = Read-TextFile (Join-Path $plansDir 'overviews/_template.md')
    $tpl = [regex]::Replace($tpl, '(?m)^# NNN — .*$', "# $num — $Capability", 1)
    Write-TextFile -Path $overview -Text $tpl
    $actions += 'overview.md created from template'
}

$planText = Read-TextFile $planFile
if ($planText -notmatch '(?m)^\s*-\s*\*\*Tổng quan khách hàng:?\*\*') {
    $nl = Get-Newline $planText
    $lines = [System.Collections.Generic.List[string]]($planText -split "\r?\n")
    $last = -1
    for ($i = 1; $i -lt [Math]::Min($lines.Count, 40); $i++) {
        if ($lines[$i] -match '^\s*-\s*\*\*[^*]+\*\*') { $last = $i }
        elseif ($lines[$i] -match '^##\s') { break }
    }
    if ($last -lt 0) { throw "Could not find the header bullet list of $planFile" }
    $lines.Insert($last + 1, '- **Tổng quan khách hàng:** [Khả năng và giá trị](overview.md)')
    Write-TextFile -Path $planFile -Text ($lines -join $nl)
    $actions += 'plan header backlink added'
}

$catalog = Join-Path $plansDir 'overviews/README.md'
$cat = Read-TextFile $catalog
if ($cat -notmatch "(?m)^\|\s*$num\s*\|") {
    $nl = Get-Newline $cat
    $row = "| $num | $Capability | [Tổng quan](../$group/$id/overview.md) | [Plan $num](../$group/$id/$id.md) |"
    $lines = [System.Collections.Generic.List[string]]($cat -split "\r?\n")
    $rows = @(); for ($i = 0; $i -lt $lines.Count; $i++) { if ($lines[$i] -match '^\|\s*(\d{3})\s*\|') { $rows += , @($i, $Matches[1]) } }
    if ($rows.Count -eq 0) { throw "No catalog rows in $catalog" }
    $after = $rows | Where-Object { [int]$_[1] -gt [int]$num } | Select-Object -First 1
    if ($after) { $lines.Insert($after[0], $row) } else { $lines.Insert($rows[-1][0] + 1, $row) }
    Write-TextFile -Path $catalog -Text ($lines -join $nl)
    $actions += 'catalog row added'
}

[pscustomobject]@{ plan = $id; overview = $overview; actions = $actions } | ConvertTo-Json -Compress
