<#
.SYNOPSIS
  Starts a Jira task in one call: task log, README row and (when a branch is given) the task worktree.
.DESCRIPTION
  Wraps New-TaskLog.ps1 and New-TaskWorktree.ps1 and records the checkout line in the log. Omit -Branch for
  read-only tasks (no worktree). Safe to run again: an existing log is kept, and an existing worktree folder
  is reported instead of recreated. Prints one JSON object; exit 1 when the worktree could not be created.
.EXAMPLE
  pwsh ai/tools/Start-JiraTask.ps1 -Key ABC-123 -Repo <repo> -Title "Filter by date" -Request "Add a date filter"
  pwsh ai/tools/Start-JiraTask.ps1 -Key ABC-123 -Repo <repo> -Branch bugfix/ABC-123-Filter-by-date
#>
param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z][A-Za-z0-9]*-\d+$')][string]$Key,
    [Parameter(Mandatory)][string]$Repo,
    [string]$Title,
    [string]$Request = 'chưa ghi',
    [string]$Branch,
    [string]$Slug,
    [string]$Base,
    [string]$Root
)
. (Join-Path $PSScriptRoot 'lib/Common.ps1')

$Root = Get-RepoRoot $Root
$cfg = Get-ProjectConfig $Root
if ($cfg.repos -notcontains $Repo) { throw "Unknown repo '$Repo': not in ai/project.json repos." }
$id = $Key.ToLowerInvariant()
$loc = Get-TaskLocation -Cfg $cfg -Root $Root -Source jira -Id $id -Repo $Repo
if (-not $Title) { $Title = $Key.ToUpperInvariant() }

$log = & (Join-Path $PSScriptRoot 'New-TaskLog.ps1') -Source jira -Id $id -Repo $Repo -Title $Title -Request $Request -Root $Root |
    ConvertFrom-Json

$wt = $null
if ($Branch) {
    if (-not $Slug) { $Slug = ($Branch -split '/')[-1].ToLowerInvariant() }
    $rel = "$($cfg.paths.worktreesDir)/wt-$Repo/$Slug"
    if (Test-Path -LiteralPath (Join-Path $Root $rel)) {
        $wt = [pscustomobject]@{ ok = $false; error = "Already exists: $rel. Check its root, branch and status before using it." }
    } else {
        try {
            $wtArgs = @{ Slug = $Slug; Branch = $Branch; Repo = $Repo; Root = $Root }
            if ($Base) { $wtArgs.Base = $Base }
            $wt = & (Join-Path $PSScriptRoot 'New-TaskWorktree.ps1') @wtArgs | ConvertFrom-Json
        } catch {
            $wt = [pscustomobject]@{ ok = $false; error = $_.Exception.Message }
        }
    }
    if ($wt.ok) {
        $text = Read-TextFile $loc.LogFile
        $line = "- $($wt.log)."
        $text = [regex]::Replace($text, '(?m)^- Checkout: chưa xác định[^\r\n]*', { $line })
        Write-TextFile -Path $loc.LogFile -Text $text
    }
}

$ok = (-not $Branch) -or [bool]$wt.ok
[pscustomobject]@{ ok = $ok; log = $loc.LogFile; logCreated = $log.created; worktree = $wt } | ConvertTo-Json -Depth 4 -Compress
if (-not $ok) { exit 1 }
