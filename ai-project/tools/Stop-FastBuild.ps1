<#
.SYNOPSIS
  Removes the fast-build worktree and branch of a task after its branch was pushed (skill `fast-build`, "Clean up when the task branch is pushed").
.DESCRIPTION
  For `fast-build-<Task>` and `migration-<Task>` (skill `add-migration`) it first checks everything, then removes:
    - the worktree must be clean;
    - no commit may exist only on that branch: `git cherry <TaskBranch> <branch> local/fast-build` prints no `+` line
      (the third argument keeps the baseline and base commits out of the result);
    - a `migration-<Task>` worktree that still exists is not removed here (finish `add-migration` step 10 first).
  Any problem stops everything before anything is removed. Then `git worktree remove` (never --force), `git branch -D`
  (the branches are local only and never merged, so -d refuses). `local/fast-build` and its worktree are never touched.
  When Windows leaves the folder deleted but the registration behind (reftable "Invalid argument"), it runs
  `git worktree prune` after checking that only this worktree is stale. Afterwards it refreshes the VS Code ignore list
  (Sync-VsCodeIgnoredRepos.ps1). Prints one JSON object.
.EXAMPLE
  pwsh ai-project/tools/Stop-FastBuild.ps1 -Repo Ticketing -Task plan-079 -TaskBranch feature/bitbucket-deploy-pipeline-improvement
#>
param(
    [Parameter(Mandatory)][string]$Repo,
    [Parameter(Mandatory)][string]$Task,
    [Parameter(Mandatory)][string]$TaskBranch,
    [string]$Root
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib/FastBuild.ps1')

$Root = Resolve-WorkspaceRoot $Root
$cfg = Get-ProjectConfig $Root
$gitRoot = Get-RepoGitRoot -Cfg $cfg -Root $Root -Repo $Repo
if ($Task -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]*$') { throw "Task must be a Jira key or kebab-case name: '$Task'" }
if (-not (Test-Branch -GitRoot $gitRoot -Name $TaskBranch)) { throw "Task branch '$TaskBranch' does not exist locally in $Repo; nothing was removed." }
$wtDir = Join-Path $Root (Join-Path $cfg.paths.worktreesDir "wt-$Repo")

$plan = @(); $blockers = @(); $report = @()
foreach ($name in "fast-build-$Task", "migration-$Task") {
    $hasBranch = Test-Branch -GitRoot $gitRoot -Name $name
    $path = Get-BranchWorktree -GitRoot $gitRoot -Branch $name
    $hasPath = [bool]$path -and (Test-Path -LiteralPath $path)
    if (-not $path) { $path = Join-Path $wtDir $name.ToLowerInvariant() }
    if (-not $hasBranch -and -not $hasPath) { $report += "${name}: nothing to remove"; continue }
    if ($hasPath -and $name -like 'migration-*') { $blockers += "$name worktree still exists at $path (finish add-migration step 10 first)"; continue }
    if ($hasPath) {
        if ($name -like 'fast-build-*') {
            $restored = Restore-WorkingTreeOverlay -FastBuildPath $path
            if ($restored -gt 0) { $report += "${name}: restored $restored synced working-tree file(s)" }
        }
        $d = Get-DirtyLines $path
        if ($d.Count -gt 0) { $blockers += "$name worktree is not clean (discard build-only leftovers there, never in the task worktree): $($d -join '; ')" }
    }
    if ($hasBranch) {
        $u = Get-UniqueCommits -GitRoot $gitRoot -TaskBranch $TaskBranch -Branch $name
        if ($u.Count -gt 0) { $blockers += "$name has commits that are not on ${TaskBranch}: $($u -join ' | ')" }
    }
    $plan += [pscustomobject]@{ Name = $name; Path = $path; HasPath = $hasPath; HasBranch = $hasBranch }
}
if ($blockers.Count -gt 0) { throw "Nothing was removed. Tell the user: $($blockers -join ' ;; ')" }

foreach ($p in $plan) {
    if ($p.HasPath) {
        $rm = Invoke-Git -Root $gitRoot -GitArgs @('worktree', 'remove', $p.Path) -AllowFail
        if ($rm.Code -ne 0) {
            if (Test-Path -LiteralPath $p.Path) { throw "git worktree remove failed for $($p.Name): $($rm.Lines -join ' | ')" }
            $dry = (Invoke-Git -Root $gitRoot -GitArgs @('worktree', 'prune', '-n', '-v')).Lines | Where-Object { $_ }
            $other = @($dry | Where-Object { $_ -notmatch [regex]::Escape($p.Name) })
            if ($other.Count -gt 0) { throw "Folder of $($p.Name) is gone but other stale worktrees exist, not pruning: $($other -join ' | ')" }
            [void](Invoke-Git -Root $gitRoot -GitArgs @('worktree', 'prune'))
            $report += "$($p.Name): folder removed, registration pruned"
        }
        else { $report += "$($p.Name): worktree removed" }
    }
    if ($p.HasBranch) {
        [void](Invoke-Git -Root $gitRoot -GitArgs @('branch', '-D', $p.Name))
        $report += "$($p.Name): branch deleted"
    }
}
$sync = Join-Path $PSScriptRoot 'Sync-VsCodeIgnoredRepos.ps1'
if (@($plan | Where-Object HasPath).Count -gt 0 -and (Test-Path -LiteralPath $sync)) {
    & $sync -Root $Root | Out-Null   # drops the entries of the removed worktrees
    $report += 'VS Code ignore list refreshed'
}
[pscustomobject]@{ ok = $true; repo = $Repo; task = $Task; taskBranch = $TaskBranch; report = $report } | ConvertTo-Json -Depth 3
