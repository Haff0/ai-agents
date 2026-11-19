<#
.SYNOPSIS
  Creates the log directory and log.md for a plan or Jira task and adds its row to the tracking README.
.DESCRIPTION
  Replaces the manual "copy template, fill header, add README row" step of task-workflow.
  Idempotent: if log.md already exists nothing is changed (append to it instead).
  Run it on the main checkout: task logs live under the docs dir and are committed to main.
.EXAMPLE
  pwsh ai/tools/New-TaskLog.ps1 -Source plan -Id 071 -Title "Plan 071 Foo" -Request "Do phase 1"
#>
param(
    [Parameter(Mandatory)][ValidateSet('plan', 'jira')][string]$Source,
    [Parameter(Mandatory)][string]$Id,
    [string]$Title,
    [string]$Request = 'chưa ghi',
    [string]$Repo,
    [string]$Root
)
. (Join-Path $PSScriptRoot 'lib/Common.ps1')

$Root = Get-RepoRoot $Root
$cfg = Get-ProjectConfig $Root
$loc = Get-TaskLocation -Cfg $cfg -Root $Root -Source $Source -Id $Id -Repo $Repo
if (-not $Title) { $Title = $loc.Id }

if (Test-Path -LiteralPath $loc.LogFile) {
    [pscustomobject]@{ created = $false; reason = 'log.md already exists, append to it'; log = $loc.LogFile } | ConvertTo-Json -Compress
    exit 0
}

if ($Source -eq 'plan') {
    if (-not $loc.PlanFile) { throw "No plan file found for '$($loc.Id)' under $($cfg.paths.plansDir)." }
    $rel = [IO.Path]::GetRelativePath($loc.TaskDir, $loc.PlanFile).Replace('\', '/')
    $sourceText = "plan trong ``$($cfg.paths.plansDir)/``"
    $sourceLink = "[$($loc.Id)]($rel)"
} else {
    $sourceText = 'Jira'
    $sourceLink = $loc.Id
}

$tpl = Read-TextFile (Join-Path $PSScriptRoot 'templates/task-log.md')
$text = $tpl.Replace('{{TITLE}}', $Title).Replace('{{SOURCE}}', $sourceText).Replace('{{SOURCE_LINK}}', $sourceLink).
    Replace('{{REQUEST}}', $Request).Replace('{{DATE}}', (Get-LondonStamp))
New-Item -ItemType Directory -Force -Path $loc.TaskDir | Out-Null
Write-TextFile -Path $loc.LogFile -Text $text

# README row (newest first, right under the table separator).
$row = "| $($loc.Id) | [log]($($loc.SubRel)/log.md) | mới tạo log, chưa làm gì |"
if (Test-Path -LiteralPath $loc.ReadmeFile) {
    $readme = Read-TextFile $loc.ReadmeFile
    $nl = Get-Newline $readme
    if ($readme -notmatch "(?m)^\|\s*$([regex]::Escape($loc.Id))\s*\|") {
        $lines = [System.Collections.Generic.List[string]]($readme -split "\r?\n")
        $sep = $lines.FindIndex({ param($l) $l -match '^\|\s*-{3,}' })
        if ($sep -lt 0) { throw "No table separator in $($loc.ReadmeFile)" }
        $lines.Insert($sep + 1, $row)
        Write-TextFile -Path $loc.ReadmeFile -Text ($lines -join $nl)
    }
} else {
    $header = @('# Tasks', '', '| Task | Log | Trạng thái |', '|------|-----|-----------|', $row, '') -join "`n"
    Write-TextFile -Path $loc.ReadmeFile -Text $header
}

[pscustomobject]@{ created = $true; log = $loc.LogFile; readme = $loc.ReadmeFile; id = $loc.Id } | ConvertTo-Json -Compress
