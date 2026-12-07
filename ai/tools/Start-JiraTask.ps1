<#
.SYNOPSIS
  Starts a Jira task in one call: task log, README row and (when a branch is given) the task worktree.
.DESCRIPTION
  Wraps New-TaskLog.ps1 and New-TaskWorktree.ps1 and records the checkout line in the log. Omit -Branch (and -Type)
  for read-only tasks (no worktree). When -Type and -BranchDescription are given instead of -Branch, builds the branch
  and commit names with the project's New-GitNames.ps1 script if present. Safe to run again: an existing log is kept,
  and an existing worktree folder is reported instead of recreated. Prints one JSON object; exit 1 when the worktree
  could not be created.
.EXAMPLE
  pwsh -NoProfile -File ai/tools/Start-JiraTask.ps1 -Key ABC-123 -Repo <repo> -Title "Filter by date" -Request "Add a date filter"
  pwsh -NoProfile -File ai/tools/Start-JiraTask.ps1 -Key ABC-123 -Repo <repo> -Type bugfix -BranchDescription "Filter by date"
  pwsh -NoProfile -File ai/tools/Start-JiraTask.ps1 -Key ABC-123 -Repo <repo> -Branch bugfix/ABC-123-Filter-by-date
#>
param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z][A-Za-z0-9]*-\d+$')][string]$Key,
    [Parameter(Mandatory)][string]$Repo,
    [string]$Title,
    [string]$Request = 'chưa ghi',
    [string]$Branch,
    [string]$Type,
    [string]$BranchDescription,
    [string]$CommitDescription,
    [string]$ParentType,
    [string]$ParentKey,
    [string]$Target,
    [string[]]$Related,
    [string]$Slug,
    [string]$Base,
    [switch]$FullCheckout,
    [switch]$ForceFetch,
    [string]$Root
)
. (Join-Path $PSScriptRoot 'lib/Common.ps1')

$Root = Get-RepoRoot $Root
$cfg = Get-ProjectConfig $Root
if ($cfg.repos -notcontains $Repo) { throw "Unknown repo '$Repo': not in ai/project.json repos." }

$gitNames = $null
if (-not $Branch -and $Type) {
    if (-not $BranchDescription) { throw 'Pass -BranchDescription when using -Type to build the branch name.' }
    $projDir = if ($cfg.projectSkillsDir) { Split-Path -Parent ($cfg.projectSkillsDir -replace '/', '\') } else { 'ai-project' }
    $namesScript = Join-Path $Root (Join-Path $projDir 'tools\New-GitNames.ps1')
    if (-not (Test-Path -LiteralPath $namesScript)) {
        throw "Cannot build branch name automatically: '$namesScript' not found. Pass -Branch explicitly."
    }
    $commitDesc = if ($CommitDescription) { $CommitDescription } else { $BranchDescription }
    $nameArgs = @{
        Type              = $Type
        Key               = $Key.ToUpperInvariant()
        BranchDescription = $BranchDescription
        CommitDescription = $commitDesc
        Repo              = $Repo
    }
    if ($ParentType) { $nameArgs.ParentType = $ParentType }
    if ($ParentKey) { $nameArgs.ParentKey = $ParentKey }
    if ($Target) { $nameArgs.Target = $Target }
    if ($Related -and $Related.Count -gt 0) { $nameArgs.Related = $Related }
    $gitNames = (& $namesScript @nameArgs) | ConvertFrom-Json
    $Branch = $gitNames.branch
    if (-not $Base -and $Target) { $Base = $gitNames.baseBranch }
}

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
            if ($FullCheckout) { $wtArgs.FullCheckout = $true }
            if ($ForceFetch) { $wtArgs.ForceFetch = $true }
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
if ($ok) {
    try {
        . (Join-Path $PSScriptRoot 'lib/RunRouting.ps1')
        $wtFull = if ($wt -and $wt.path) { [string]$wt.path } else { '' }
        if ($wtFull) {
            Register-AiWorktreeRun -RunId $id -Worktree $wtFull -Key $Key.ToUpperInvariant() -Source 'jira' -Repo $Repo -Branch $Branch
        } else {
            Set-ActiveAiRun -RunId $id -Key $Key.ToUpperInvariant() -Repo $Repo -Worktree ''
        }
        [void](Update-AiRunState -RunId $id -Patch @{
                key          = $Key.ToUpperInvariant()
                repo         = $Repo
                branch       = $(if ($Branch) { $Branch } else { $null })
                worktree     = $(if ($wtFull) { $wtFull } else { $null })
                logFile      = $loc.LogFile
                workflowStep = 1
                step         = 'intake'
                status       = 'running'
                summary      = "$Title - $Request"
            })
        Add-AiRunEvent -RunId $id -Phase 'intake' -Status 'ok' -Message "Started Jira task $($Key.ToUpperInvariant()) ($Repo)."
    }
    catch { }
}
[pscustomobject]@{ ok = $ok; log = $loc.LogFile; logCreated = $log.created; gitNames = $gitNames; worktree = $wt } | ConvertTo-Json -Depth 4 -Compress
if (-not $ok) { exit 1 }
