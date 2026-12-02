<#
.SYNOPSIS
  Collects common read-only Git and task context for a repo/worktree in one PowerShell call.
.DESCRIPTION
  Replaces 4-5 separate Invoke-Git.ps1 calls at the start of a task (rev-parse, branch, status,
  remote, recent log, sparse-checkout flag, and optional Jira log existence check). Runs strictly
  through the git gateway and prints one compact JSON object.
.EXAMPLE
  pwsh -NoProfile -File ai/tools/Get-RepoSnapshot.ps1 -Path worktree/wt-Membership/ys-12381 -TaskKey YS-12381
  pwsh -NoProfile -File ai/tools/Get-RepoSnapshot.ps1 -Path src/Ticketing -LogCount 3
#>
param(
    [string]$Path = (Get-Location).Path,
    [int]$LogCount = 5,
    [string]$TaskKey,
    [string]$Root
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib/Common.ps1')

$Root = Get-RepoRoot $Root
$cfg = Get-ProjectConfig $Root
$targetFull = if ([IO.Path]::IsPathRooted($Path)) { [IO.Path]::GetFullPath($Path) } else { [IO.Path]::GetFullPath((Join-Path $Root $Path)) }
if (-not (Test-Path -LiteralPath $targetFull)) { throw "Path not found: $targetFull" }

$top = ((Invoke-Git -Root $targetFull -GitArgs @('rev-parse', '--show-toplevel')).Lines -join '').Trim()
$branch = ((Invoke-Git -Root $targetFull -GitArgs @('branch', '--show-current')).Lines -join '').Trim()
$headSha = ((Invoke-Git -Root $targetFull -GitArgs @('rev-parse', '--short', 'HEAD')).Lines -join '').Trim()
$statusLines = @((Invoke-Git -Root $targetFull -GitArgs @('status', '--short')).Lines | Where-Object { $_ })
$remoteUrl = ((Invoke-Git -Root $targetFull -GitArgs @('remote', 'get-url', 'origin') -AllowFail).Lines -join '').Trim()
$sparseRaw = ((Invoke-Git -Root $targetFull -GitArgs @('config', '--bool', 'core.sparseCheckout') -AllowFail).Lines -join '').Trim()
$recentCommits = if ($LogCount -gt 0) {
    @((Invoke-Git -Root $targetFull -GitArgs @('log', "-n", "$LogCount", '--oneline') -AllowFail).Lines | Where-Object { $_ })
} else { @() }

# Infer repo name from path
$norm = ($top -replace '\\', '/').TrimEnd('/')
$repoName = $null
if ($norm -match '/wt-([^/]+)/[^/]+$') {
    $cand = $Matches[1]
    if ($cfg.repos -contains $cand) { $repoName = $cand }
} else {
    $leaf = Split-Path -Leaf ($top -replace '/', '\')
    if ($cfg.repos -contains $leaf) { $repoName = $leaf }
    elseif ($norm -ieq (($Root -replace '\\', '/').TrimEnd('/'))) { $repoName = $cfg.project }
}

$devBranch = if ($repoName -and ($cfg.repos -contains $repoName)) {
    Get-DefaultBase -Cfg $cfg -Root $Root -Repo $repoName
} else { $null }

$existingLog = $null
if ($TaskKey -and $repoName -and ($cfg.repos -contains $repoName)) {
    $loc = Get-TaskLocation -Cfg $cfg -Root $Root -Source jira -Id $TaskKey.ToLowerInvariant() -Repo $repoName
    if (Test-Path -LiteralPath $loc.LogFile -PathType Leaf) {
        $existingLog = $loc.LogFile
    }
}

[pscustomobject]@{
    ok             = $true
    toplevel       = $top
    repo           = $repoName
    branch         = $branch
    devBranch      = $devBranch
    headSha        = $headSha
    statusClean    = ($statusLines.Count -eq 0)
    statusCount    = $statusLines.Count
    statusLines    = @($statusLines | Select-Object -First 30)
    sparseCheckout = ($sparseRaw -eq 'true')
    remote         = $remoteUrl
    recentCommits  = $recentCommits
    existingLog    = $existingLog
} | ConvertTo-Json -Depth 4
