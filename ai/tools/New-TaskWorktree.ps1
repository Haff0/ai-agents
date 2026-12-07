<#
.SYNOPSIS
  Creates and verifies a task worktree per ai/rules/worktree.md.
.DESCRIPTION
  Steps: fetch, fast-forward the base (when it is not checked out and origin is ahead, start from origin/<base>),
  `git worktree add <worktreesDir>/wt-<Repo>/<slug> -b <branch> <start>` (never under
  .claude/worktrees). <Repo> defaults to the project in ai/project.json; the base defaults to that repo's devBranch
  from the file named by project.json reposFile, else main. Repos listed in project.json repos live under reposDir, then the four mandatory checks. Prints one JSON object with the path and check results.
  Branch defaults: plan -> plan/<NNN>-<slug>; otherwise -Branch is required.
.EXAMPLE
  pwsh ai/tools/New-TaskWorktree.ps1 -Slug plan-071-foo -Plan 071-foo
  pwsh ai/tools/New-TaskWorktree.ps1 -Slug fix-filter -Branch feature/KEY-123-Filter -Repo <repo> -Base <dev-branch>
#>
param(
    [Parameter(Mandatory)][string]$Slug,
    [string]$Plan,
    [string]$Branch,
    [string]$Repo,
    [string]$Base,
    [string]$Root,
    [switch]$NoPull,
    [switch]$ForceFetch,
    [int]$FetchTtlSeconds = 300,
    [switch]$FullCheckout
)
. (Join-Path $PSScriptRoot 'lib/Common.ps1')

$Root = Get-RepoRoot $Root
$cfg = Get-ProjectConfig $Root
if (-not $Repo) { $Repo = $cfg.project }
$gitRoot = Get-RepoGitRoot -Cfg $cfg -Root $Root -Repo $Repo
if (-not $Base) { $Base = Get-DefaultBase -Cfg $cfg -Root $Root -Repo $Repo }
$repoSettings = Get-RepoSettings -Cfg $cfg -Root $Root -Repo $Repo
$sparsePatterns = @()
if (-not $FullCheckout -and $repoSettings -and $repoSettings.sparseExcludePatterns) {
    $sparsePatterns = @($repoSettings.sparseExcludePatterns | Where-Object { $_ })
}
if (-not $Branch) {
    if (-not $Plan) { throw 'Pass -Plan (branch plan/<id>) or -Branch.' }
    $Branch = "plan/$Plan"
}
if ($Slug -notmatch '^[a-z0-9][a-z0-9._-]*$') { throw "Slug must be kebab-case: '$Slug'" }

$rel = "$($cfg.paths.worktreesDir)/wt-$Repo/$Slug"
$path = Join-Path $Root $rel
if (Test-Path -LiteralPath $path) { throw "Already exists: $rel" }

$fetchRes = Invoke-GitFetchCached -Root $gitRoot -TtlSeconds $FetchTtlSeconds -Force:$ForceFetch
$cur = (Invoke-Git -Root $gitRoot -GitArgs @('branch', '--show-current')).Lines -join ''
$start = $Base
$addOptions = @()
if (-not $NoPull -and $cur -eq $Base) {
    $pull = Invoke-Git -Root $gitRoot -GitArgs @('pull', '--ff-only', 'origin', $Base) -AllowFail
    if ($pull.Code -ne 0) { throw "pull --ff-only $Base failed (not creating the worktree): $($pull.Lines -join ' | ')" }
} elseif (-not $NoPull) {
    # The main checkout is on another branch, so the local base is not pulled: start from origin when it is ahead.
    $remote = "refs/remotes/origin/$Base"
    if ((Invoke-Git -Root $gitRoot -GitArgs @('rev-parse', '--verify', '--quiet', $remote) -AllowFail).Code -eq 0) {
        $local = "refs/heads/$Base"
        $hasLocal = (Invoke-Git -Root $gitRoot -GitArgs @('rev-parse', '--verify', '--quiet', $local) -AllowFail).Code -eq 0
        $isBehind = (-not $hasLocal) -or
            (Invoke-Git -Root $gitRoot -GitArgs @('merge-base', '--is-ancestor', $local, $remote) -AllowFail).Code -eq 0
        if ($isBehind) {
            $start = "origin/$Base"
            $addOptions = @('--no-track')
        } elseif ((Invoke-Git -Root $gitRoot -GitArgs @('merge-base', '--is-ancestor', $remote, $local) -AllowFail).Code -ne 0) {
            throw "Local $Base and origin/$Base have diverged (not creating the worktree)."
        }
    }
}
$useSparse = ($sparsePatterns.Count -gt 0)
if ($useSparse) {
    [void](Invoke-Git -Root $gitRoot -GitArgs (@('worktree', 'add', '--no-checkout') + $addOptions + @($path, '-b', $Branch, $start)))
    [void](Invoke-Git -Root $path -GitArgs (@('sparse-checkout', 'set', '--no-cone', '/*') + $sparsePatterns))
    [void](Invoke-Git -Root $path -GitArgs @('checkout', $Branch))
} else {
    [void](Invoke-Git -Root $gitRoot -GitArgs (@('worktree', 'add') + $addOptions + @($path, '-b', $Branch, $start)))
}

$top = (Invoke-Git -Root $path -GitArgs @('rev-parse', '--show-toplevel')).Lines -join ''
$br = (Invoke-Git -Root $path -GitArgs @('branch', '--show-current')).Lines -join ''
$st = (Invoke-Git -Root $path -GitArgs @('status', '--short')).Lines
$rem = (Invoke-Git -Root $path -GitArgs @('remote', '-v')).Lines | Select-Object -First 1
$ok = ($br -eq $Branch) -and (@($st).Count -eq 0) -and ([bool]$rem)
if ($ok) {
    try {
        . (Join-Path $PSScriptRoot 'lib/RunRouting.ps1')
        $runSource = if ($Plan) { 'plan' } else { 'jira' }
        $jiraMatch = [regex]::Match("$Branch $Slug", '(?i)\b([a-z]{2,10}-\d{2,6})\b')
        $runKey = if (-not $Plan -and $jiraMatch.Success) { $jiraMatch.Groups[1].Value.ToUpperInvariant() } else { '' }
        $rawRunId = if ($Plan) {
            if ($Plan -match '^plan-') { $Plan } else { "plan-$Plan" }
        } elseif ($jiraMatch.Success) {
            $jiraMatch.Groups[1].Value
        } else {
            $Slug
        }
        Register-AiWorktreeRun -RunId $rawRunId -Worktree $path -Key $runKey -Source $runSource -Repo $Repo -Branch $Branch
    }
    catch { }
}
[pscustomobject]@{
    ok = $ok; path = $path; branch = $br; base = $Base; startPoint = $start; toplevel = $top; statusClean = (@($st).Count -eq 0); remote = $rem
    fetchSkipped = [bool]$fetchRes.Skipped; sparseCheckout = $useSparse
    log = "Checkout: $rel, branch $Branch, base $Base"
} | ConvertTo-Json -Compress
if (-not $ok) { exit 1 }
