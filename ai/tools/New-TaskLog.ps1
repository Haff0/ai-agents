<#
.SYNOPSIS
  Creates the log directory and log.md for a plan task, Jira task or PR review (-Source review) and adds its row to the tracking README.
.DESCRIPTION
  Replaces the manual "copy template, fill header, add README row" step of task-workflow.
  Idempotent: if log.md already exists nothing is changed (append to it instead).
  Run it on the main checkout: task logs live under the docs dir and are committed to main.
.EXAMPLE
  pwsh ai/tools/New-TaskLog.ps1 -Source plan -Id 071 -Title "Plan 071 Foo" -Request "Do phase 1"
#>
param(
    [Parameter(Mandatory)][ValidateSet('plan', 'jira', 'review')][string]$Source,
    [Parameter(Mandatory)][string]$Id,
    [string]$Title,
    [string]$Request = 'chưa ghi',
    [string]$Repo,
    [string]$SourceLink,
    [string]$Root
)
. (Join-Path $PSScriptRoot 'lib/Common.ps1')

$Root = Get-RepoRoot $Root
$cfg = Get-ProjectConfig $Root
$loc = Get-TaskLocation -Cfg $cfg -Root $Root -Source $Source -Id $Id -Repo $Repo
$displayId = if ($Source -eq 'jira') { $loc.Id.ToUpperInvariant() } else { $loc.Id }
if (-not $Title) { $Title = $displayId }

if (Test-Path -LiteralPath $loc.LogFile) {
    [pscustomobject]@{ created = $false; reason = 'log.md already exists, append to it'; log = $loc.LogFile } | ConvertTo-Json -Compress
    exit 0
}

if ($Source -eq 'plan') {
    if (-not $loc.PlanFile) { throw "No plan file found for '$($loc.Id)' under $($cfg.paths.plansDir)." }
    $rel = [IO.Path]::GetRelativePath($loc.TaskDir, $loc.PlanFile).Replace('\', '/')
    $sourceText = "plan trong ``$($cfg.paths.plansDir)/``"
    $sourceLink = "[$($loc.Id)]($rel)"
} elseif ($Source -eq 'review') {
    $sourceText = 'pull request (review)'
    $sourceLink = if ($SourceLink) { $SourceLink } else { $displayId }
} else {
    $sourceText = 'Jira'
    $sourceLink = $displayId
}

$tpl = Read-TextFile (Join-Path $PSScriptRoot 'templates/task-log.md')
$text = $tpl.Replace('{{TITLE}}', $Title).Replace('{{SOURCE}}', $sourceText).Replace('{{SOURCE_LINK}}', $sourceLink).
    Replace('{{REQUEST}}', $Request).Replace('{{DATE}}', (Get-LondonStamp))
New-Item -ItemType Directory -Force -Path $loc.TaskDir | Out-Null
Write-TextFile -Path $loc.LogFile -Text $text

# README row (newest first, right under the table separator), one cell per header column.
$logCell = "[log]($($loc.SubRel)/log.md)"
$statusCell = 'mới tạo log, chưa làm gì'
if (Test-Path -LiteralPath $loc.ReadmeFile) {
    $readme = Read-TextFile $loc.ReadmeFile
    $nl = Get-Newline $readme
    if ($readme -notmatch "(?im)^\|\s*$([regex]::Escape($displayId))(?:\s*\||[\s(])") {
        $lines = [System.Collections.Generic.List[string]]($readme -split "\r?\n")
        $table = Get-TrackingTable -Lines $lines.ToArray()
        if (-not $table) { throw "No table separator in $($loc.ReadmeFile)" }
        # Header item 0 is the empty text before the first pipe; column 1 is the task id.
        $cells = for ($c = 1; $c -lt $table.Header.Count; $c++) {
            if ($c -eq 1) { $displayId; continue }
            switch -Regex ($table.Header[$c]) {
                '^(Tiêu đề|Title)$' { $Title -replace '\|', '/' }
                '^(Trạng thái|Status)$' { $statusCell }
                '^Log$' { $logCell }
                default { '' }
            }
        }
        $lines.Insert($table.Separator + 1, "| $($cells -join ' | ') |")
        Write-TextFile -Path $loc.ReadmeFile -Text ($lines -join $nl)
    }
} else {
    $row = "| $displayId | $logCell | $statusCell |"
    $header = @('# Tasks', '', '| Task | Log | Trạng thái |', '|------|-----|-----------|', $row, '') -join "`n"
    Write-TextFile -Path $loc.ReadmeFile -Text $header
}

[pscustomobject]@{ created = $true; log = $loc.LogFile; readme = $loc.ReadmeFile; id = $displayId } | ConvertTo-Json -Compress
