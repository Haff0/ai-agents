<#
.SYNOPSIS
  Updates the "Trạng thái hiện tại" block at the top of a task log and the task's row in the tracking README.
.DESCRIPTION
  Replaces the end-of-turn manual edits of task-workflow. Only the status block and the status cell of
  the README row change; log entries are never touched (they are append-only).
.EXAMPLE
  pwsh ai/tools/Set-TaskStatus.ps1 -Source plan -Id 071-foo -Status "in-progress — phase 1 xong" -Step "6 (bàn giao)" -Next "người dùng duyệt phase 2" -Owner "người dùng"
#>
param(
    [Parameter(Mandatory)][ValidateSet('plan', 'jira', 'review')][string]$Source,
    [Parameter(Mandatory)][string]$Id,
    [Parameter(Mandatory)][string]$Status,
    [string]$Step,
    [string]$Next,
    [string]$Owner = 'AI',
    [string]$Repo,
    [string]$Root
)
. (Join-Path $PSScriptRoot 'lib/Common.ps1')

$Root = Get-RepoRoot $Root
$cfg = Get-ProjectConfig $Root
$loc = Get-TaskLocation -Cfg $cfg -Root $Root -Source $Source -Id $Id -Repo $Repo
if (-not (Test-Path -LiteralPath $loc.LogFile)) { throw "No log at $($loc.LogFile); run New-TaskLog.ps1 first." }

$status1 = ($Status -replace '[\r\n]+', ' ').Trim()

# --- log.md status block ---
$text = Read-TextFile $loc.LogFile
$nl = Get-Newline $text
$lines = [System.Collections.Generic.List[string]]($text -split "\r?\n")
$start = $lines.FindIndex({ param($l) $l -match '^##\s+Trạng thái hiện tại\s*$' })
if ($start -lt 0) { throw 'Log has no "## Trạng thái hiện tại" section.' }
$end = $start + 1
while ($end -lt $lines.Count -and $lines[$end] -notmatch '^##\s') { $end++ }

# Only the lines being set are replaced; Step, Next and any other line stay as they are when not passed.
$block = [System.Collections.Generic.List[string]]::new()
for ($i = $start + 1; $i -lt $end; $i++) {
    if ($lines[$i].Trim()) { $block.Add($lines[$i]) }
}
function Set-BlockLine([string]$pattern, [string]$line, [int]$insertAt) {
    $at = $block.FindIndex([Predicate[string]] { param($l) $l -match $pattern })
    if ($at -ge 0) { $block[$at] = $line }
    else { $block.Insert([Math]::Min($insertAt, $block.Count), $line) }
}
Set-BlockLine '^- (Trạng thái|Status):' "- Trạng thái: $status1" 0
if ($Step) { Set-BlockLine '^- Bước hiện tại:' "- Bước hiện tại: $Step" 1 }
if ($Next) { Set-BlockLine '^- Next\b' "- Next (owner: $Owner): $Next" ([int]::MaxValue) }
$block.Add('')
$lines.RemoveRange($start + 1, $end - $start - 1)
$lines.InsertRange($start + 1, $block)
Write-TextFile -Path $loc.LogFile -Text ($lines -join $nl)

# --- README row ---
$rowUpdated = $false
if (Test-Path -LiteralPath $loc.ReadmeFile) {
    $readme = Read-TextFile $loc.ReadmeFile
    $rnl = Get-Newline $readme
    $rl = $readme -split "\r?\n"
    $pat = "(?i)^\|\s*$([regex]::Escape($loc.Id))(?:\s*\||[\s(])"
    # Keep README status cells concise (full details live in log.md).
    $readmeStatus = ($status1 -replace '\|', '/')
    if ($readmeStatus.Length -gt 120) { $readmeStatus = $readmeStatus.Substring(0, 117).TrimEnd() + '...' }
    # Only the status cell changes; its column comes from the table header (third column when unnamed).
    $statusAt = 3
    $table = Get-TrackingTable -Lines $rl
    if ($table) {
        for ($c = 1; $c -lt $table.Header.Count; $c++) {
            if ($table.Header[$c] -match '^(Trạng thái|Status)$') { $statusAt = $c; break }
        }
    }
    for ($i = 0; $i -lt $rl.Count; $i++) {
        if ($rl[$i] -match $pat) {
            $cells = Split-TableRow $rl[$i]
            if ($cells.Count -gt $statusAt) {
                $cells[$statusAt] = " $readmeStatus "
                $rl[$i] = ($cells -join '|') + '|'
                $rowUpdated = $true
            }
            break
        }
    }
    if ($rowUpdated) { Write-TextFile -Path $loc.ReadmeFile -Text ($rl -join $rnl) }
}

[pscustomobject]@{ log = $loc.LogFile; readmeRowUpdated = $rowUpdated } | ConvertTo-Json -Compress
