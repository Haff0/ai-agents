<#
.SYNOPSIS
  Checks, commits and delivers the migration made by Start-AddMigration.ps1, then removes the migration worktree (skill `add-migration`, steps 7 to 10).
.DESCRIPTION
  1. Checks `git status` of `worktree/wt-<Repo>/migration-<task>`: only the new `<timestamp>_<Name>.cs` and `.Designer.cs` files and
     the changed `*ModelSnapshot.cs` of a context may be new or modified (plus the untracked BoApi/MigrationDesign folder).
     Anything else stops the script before anything is committed.
  2. Commits those files by explicit path with -Message. The message lands on the task branch, so it must follow the project's commit
     convention (ai-project/git-policy.json) unless the task branch is a relaxed one such as plan/*.
  3. Cherry-picks the commit into the task worktree (the worktree that has -TaskBranch checked out). A ModelSnapshot conflict is
     solved by taking the migration commit's file, but only when the task branch has not moved since Start-AddMigration merged it;
     any other conflicting file stops the script with the cherry-pick left in progress.
  4. Deletes BoApi/MigrationDesign and removes the migration worktree (never --force except for ignored files, and only when the status is clean;
     a deleted folder with a stale registration is pruned after checking that only this worktree is stale), then refreshes the VS Code ignore list.
  The branch `migration-<Task>` stays until the task branch is pushed (Stop-FastBuild.ps1). Never pushes, never touches a database. Prints one JSON object.
.EXAMPLE
  pwsh ai-project/tools/Finish-AddMigration.ps1 -Repo Stock -Task YS-12559 -TaskBranch feature/YS-12559-Add-flag -Name AddFlag -Message 'feature: YS-12559 Add migration for flag'
#>
param(
    [Parameter(Mandatory)][string]$Repo,
    [Parameter(Mandatory)][string]$Task,
    [Parameter(Mandatory)][string]$TaskBranch,
    [Parameter(Mandatory)][string]$Name,
    [Parameter(Mandatory)][string]$Message,
    [string]$Root
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib/AddMigration.ps1')

$Root = Resolve-WorkspaceRoot $Root
$cfg = Get-ProjectConfig $Root
$gitRoot = Get-RepoGitRoot -Cfg $cfg -Root $Root -Repo $Repo
if ($Task -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]*$') { throw "Task must be a Jira key or kebab-case name: '$Task'" }
if ($Name -notmatch '^[A-Za-z][A-Za-z0-9_]*$') { throw "Migration name must be a C# identifier: '$Name'" }
if (-not (Test-Branch -GitRoot $gitRoot -Name $TaskBranch)) { throw "Task branch '$TaskBranch' does not exist locally in $Repo." }
$branch = "migration-$Task"
$wt = Get-BranchWorktree -GitRoot $gitRoot -Branch $branch
if (-not $wt -or -not (Test-Path -LiteralPath $wt)) { throw "No worktree of branch $branch. Run Start-AddMigration.ps1 first." }
$taskWt = Get-BranchWorktree -GitRoot $gitRoot -Branch $TaskBranch
if (-not $taskWt -or -not (Test-Path -LiteralPath $taskWt)) { throw "No worktree has $TaskBranch checked out: create the task worktree first (the migration is cherry-picked there)." }

# Message: one line, no attribution, and the project's convention when the task branch needs it (the commit lands on the task branch).
if ($Message -match "[\r\n]") { throw 'The commit message must be one line.' }
if ($Message -match '(?i)co-authored-by|generated with') { throw 'No attribution lines in the commit message.' }
$policyFile = if ($cfg.gitPolicyFile) { Join-Path $Root $cfg.gitPolicyFile } else { $null }
if ($policyFile -and (Test-Path -LiteralPath $policyFile)) {
    $p = (Get-Content -LiteralPath $policyFile -Raw -Encoding UTF8 | ConvertFrom-Json).projects
    $relaxed = @($p.relaxedMessageBranches | Where-Object { $_ -and $TaskBranch -match $_ }).Count -gt 0
    if (-not $relaxed -and $p.commitPattern -and $Message -notmatch $p.commitPattern) { throw "Message does not follow the commit convention ($($p.commitHint)): '$Message'" }
    if ($p.maxSubject -and $Message.Length -gt [int]$p.maxSubject) { throw "Message is longer than $($p.maxSubject) characters." }
}

# 1. what changed
$lines = @((Invoke-Git -Root $wt -GitArgs @('status', '--short', '--untracked-files=all')).Lines | Where-Object { $_ })
$paths = @(); $odd = @()
foreach ($l in $lines) {
    if ($l.Length -lt 4) { $odd += $l; continue }
    $code = $l.Substring(0, 2); $f = $l.Substring(3).Trim('"')
    if ($f.StartsWith("$($script:MigrationDesignRel)/")) { continue }
    $isNew = ($code -eq '??' -or $code -match 'A')
    $isMigration = $isNew -and $f -match '^BoApi/Entities/(.+/)?Migrations/(.+/)?\d{14}_' + [regex]::Escape($Name) + '(\.Designer)?\.cs$'
    $isSnapshot = ($code -match 'M') -and $f -match '^BoApi/Entities/(.+/)?Migrations/(.+/)?\w+ModelSnapshot\.cs$'
    if ($isMigration -or $isSnapshot) { $paths += $f } else { $odd += $l }
}
if ($odd.Count -gt 0) { throw "Unexpected changes in $wt, nothing was committed. The model change may not be what the user intended; stop and report: $($odd -join ' | ')" }
if (@($paths | Where-Object { $_ -match '\.Designer\.cs$' }).Count -eq 0) { throw "No new migration named '$Name' in $wt. Run Start-AddMigration.ps1 -Name $Name first." }

# 2. commit
foreach ($f in $paths) { [void](Invoke-Git -Root $wt -GitArgs @('add', '--', $f)) }
[void](Invoke-Git -Root $wt -GitArgs @('commit', '-m', $Message))
$sha = ((Invoke-Git -Root $wt -GitArgs @('rev-parse', 'HEAD')).Lines -join '').Trim()

# 3. cherry-pick into the task worktree
$taskMoved = (Invoke-Git -Root $gitRoot -GitArgs @('merge-base', '--is-ancestor', $TaskBranch, "$sha^") -AllowFail).Code -ne 0
$resolved = @()
# If the task worktree was created with sparse-checkout excluding Migrations/, disable it before cherry-picking a migration commit.
$isSparse = ((Invoke-Git -Root $taskWt -GitArgs @('config', '--bool', 'core.sparseCheckout') -AllowFail).Lines -join '').Trim()
if ($isSparse -eq 'true') {
    [void](Invoke-Git -Root $taskWt -GitArgs @('sparse-checkout', 'disable'))
}
$cp = Invoke-Git -Root $taskWt -GitArgs @('cherry-pick', $sha) -AllowFail
if ($cp.Code -ne 0) {
    $conf = @((Invoke-Git -Root $taskWt -GitArgs @('diff', '--name-only', '--diff-filter=U') -AllowFail).Lines | Where-Object { $_ })
    $other = @($conf | Where-Object { $_ -notmatch 'ModelSnapshot\.cs$' })
    if ($conf.Count -eq 0 -or $other.Count -gt 0 -or $taskMoved) {
        $why = if ($taskMoved) { "the task branch moved since the migration worktree merged it (someone changed the model)" } elseif ($other.Count -gt 0) { "conflict outside the ModelSnapshot: $($other -join ', ')" } else { $cp.Lines -join ' | ' }
        [ordered]@{
            ok = $false; commit = $sha; taskWorktree = $taskWt; conflicts = $conf
            next = "Cherry-pick stopped ($why). It is left in progress in $taskWt; resolve it there or run 'cherry-pick --abort', and tell the user. The migration worktree $wt is kept."
        } | ConvertTo-Json -Depth 4
        exit 2
    }
    # The snapshot of the migration commit holds the whole model; the task branch's copy lacks the new lines.
    foreach ($f in $conf) {
        Copy-Item -LiteralPath (Join-Path $wt $f) -Destination (Join-Path $taskWt $f) -Force
        [void](Invoke-Git -Root $taskWt -GitArgs @('add', '--', $f))
        $resolved += $f
    }
    $env:GIT_EDITOR = 'true'
    try { [void](Invoke-Git -Root $taskWt -GitArgs @('cherry-pick', '--continue')) } finally { Remove-Item Env:GIT_EDITOR -ErrorAction SilentlyContinue }
}
$picked = ((Invoke-Git -Root $taskWt -GitArgs @('rev-parse', 'HEAD')).Lines -join '').Trim()

# 4. remove the migration worktree
$design = Join-Path $wt $script:MigrationDesignRel
if (Test-Path -LiteralPath $design) { Remove-Item -LiteralPath $design -Recurse -Force }
$report = @()
$rm = Invoke-Git -Root $gitRoot -GitArgs @('worktree', 'remove', $wt) -AllowFail
if ($rm.Code -ne 0 -and (Test-Path -LiteralPath $wt)) {
    # Only ignored files (bin/obj) may remain; the gateway refuses --force when the status shows anything else.
    $rm = Invoke-Git -Root $gitRoot -GitArgs @('worktree', 'remove', '--force', $wt) -AllowFail
    if ($rm.Code -ne 0 -and (Test-Path -LiteralPath $wt)) { throw "Cherry-picked as $picked, but git worktree remove failed: $($rm.Lines -join ' | ')" }
}
if ($rm.Code -ne 0) {
    # Windows can delete the folder and then fail on the registration (reftable "Invalid argument").
    $dry = @((Invoke-Git -Root $gitRoot -GitArgs @('worktree', 'prune', '-n', '-v')).Lines | Where-Object { $_ })
    $other = @($dry | Where-Object { $_ -notmatch [regex]::Escape($branch) -and $_ -notmatch [regex]::Escape((Split-Path -Leaf $wt)) })
    if ($other.Count -gt 0) { throw "Cherry-picked as $picked. Folder is gone but other stale worktrees exist, not pruning: $($other -join ' | ')" }
    [void](Invoke-Git -Root $gitRoot -GitArgs @('worktree', 'prune'))
    $report += 'folder removed, registration pruned'
}
else { $report += 'worktree removed' }
$sync = Join-Path $PSScriptRoot 'Sync-VsCodeIgnoredRepos.ps1'
if (Test-Path -LiteralPath $sync) { & $sync -Root $Root | Out-Null; $report += 'VS Code ignore list refreshed' }

[ordered]@{
    ok = $true; repo = $Repo; task = $Task; migrationCommit = $sha; taskBranch = $TaskBranch; taskWorktree = $taskWt; taskHead = $picked
    files = $paths; snapshotResolved = $resolved; report = $report
    next = "Log the commands, commit $sha and the cherry-pick result in the task log. Branch $branch stays until the task branch is pushed (Stop-FastBuild.ps1)."
} | ConvertTo-Json -Depth 4
