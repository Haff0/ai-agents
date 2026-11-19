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
    [Parameter(Mandatory)][ValidateSet('plan', 'jira')][string]$Source,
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

$block = [System.Collections.Generic.List[string]]::new()
$block.Add("- Trạng thái: $status1")
if ($Step) { $block.Add("- Bước hiện tại: $Step") }
if ($Next) { $block.Add("- Next (owner: $Owner): $Next") }
# Keep any extra non-bullet text? The block is machine-owned: replace whole body, keep one blank line before the next heading.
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
    $pat = "^\|\s*$([regex]::Escape($loc.Id))\s*\|"
    for ($i = 0; $i -lt $rl.Count; $i++) {
        if ($rl[$i] -match $pat) {
            $cells = $rl[$i].Split('|')   # '', id, log, status..., ''
            if ($cells.Count -ge 4) {
                $rl[$i] = "|$($cells[1])|$($cells[2])| " + ($status1 -replace '\|', '/') + ' |'
                $rowUpdated = $true
            }
            break
        }
    }
    if ($rowUpdated) { Write-TextFile -Path $loc.ReadmeFile -Text ($rl -join $rnl) }
}

[pscustomobject]@{ log = $loc.LogFile; readmeRowUpdated = $rowUpdated } | ConvertTo-Json -Compress
