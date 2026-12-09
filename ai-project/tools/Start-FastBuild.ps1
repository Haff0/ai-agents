<#
.SYNOPSIS
  Prepares the fast-build task worktree (skill `fast-build`, "Prepare the task worktree"): one command instead of eight.
.DESCRIPTION
  1. Makes sure the base worktree `worktree/wt-<Repo>/fast-build` exists (branch `local/fast-build`, created by the skill).
     Every worktree it creates is first registered with Sync-VsCodeIgnoredRepos.ps1 so VS Code Source Control never shows it.
  2. Updates the base: `fetch origin` and merge `origin/<devBranch>`. A conflict aborts that merge and stops.
  3. Creates `worktree/wt-<Repo>/fast-build-<Task>` on branch `fast-build-<Task>` (local only, push blocked) when it is
     missing, and copies the base `bin/obj` into it (Copy-BuildCache.ps1). An existing worktree is reused.
  4. Merges `local/fast-build` and then -TaskBranch into it.
  5. Unless -NoSyncWorkingTree is set, overlays any uncommitted changes from -TaskWorktree (or the worktree currently
     checked out on -TaskBranch) into the fast-build worktree, backing up the original files in gitdir so subsequent
     Start-FastBuild.ps1 or Stop-FastBuild.ps1 calls restore them cleanly without needing a commit or `git apply`.
  It never builds, never pushes and never touches a database. It stops with an error when a worktree has unrelated
  uncommitted changes, and with exit code 2 when a merge into the task worktree conflicts (the merge is left in
  progress so the conflict can be resolved there). Prints one JSON object.
  -BaseOnly stops after step 2 (what `add-migration` needs). -SkipBaseUpdate skips step 2 (offline, or tests).
.EXAMPLE
  pwsh -NoProfile -File ai-project/tools/Start-FastBuild.ps1 -Repo Ticketing -Task plan-079 -TaskBranch feature/bitbucket-deploy-pipeline-improvement
  pwsh -NoProfile -File ai-project/tools/Start-FastBuild.ps1 -Repo Stock -BaseOnly
#>
param(
    [Parameter(Mandatory)][string]$Repo,
    [string]$Task,
    [string]$TaskBranch,
    [string]$TaskWorktree,
    [string]$Root,
    [switch]$BaseOnly,
    [switch]$SkipBaseUpdate,
    [switch]$ForceFetch,
    [int]$FetchTtlSeconds = 300,
    [switch]$AllowDivergedBranch,
    [switch]$NoSyncWorkingTree
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib/FastBuild.ps1')

$Root = Resolve-WorkspaceRoot $Root
$cfg = Get-ProjectConfig $Root
$gitRoot = Get-RepoGitRoot -Cfg $cfg -Root $Root -Repo $Repo
$dev = Get-DefaultBase -Cfg $cfg -Root $Root -Repo $Repo
if (-not $BaseOnly) {
    if (-not $Task) { throw 'Pass -Task <kebab-case task name> (or -BaseOnly).' }
    if ($Task -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]*$') { throw "Task must be a Jira key or kebab-case name: '$Task'" }
    if ($TaskBranch -and -not $AllowDivergedBranch -and $TaskBranch -match '^(hotfix|prelive|release)/') {
        throw "TaskBranch '$TaskBranch' is a hotfix/prelive/release branch and local/fast-build tracks '$dev'. Check TargetFramework and divergence with 'git rev-list --left-right --count local/fast-build...$TaskBranch', then use ai-project/tools/Invoke-HotfixBuild.ps1 after user approval (or pass -AllowDivergedBranch to force)."
    }
}
$wtDir = Join-Path $Root (Join-Path $cfg.paths.worktreesDir "wt-$Repo")
$basePath = Join-Path $wtDir 'fast-build'
$warnings = @()

# 1. base worktree
if (-not (Test-Branch -GitRoot $gitRoot -Name 'local/fast-build')) {
    throw "Branch local/fast-build does not exist in $Repo. Create the base first (skill fast-build, 'Create or recreate the base')."
}
function Register-VsCodeIgnore([string]$Path) {
    # VS Code does not close a repository it has already opened, so a new build worktree must be registered BEFORE it exists.
    $sync = Join-Path $PSScriptRoot 'Sync-VsCodeIgnoredRepos.ps1'
    if (Test-Path -LiteralPath $sync) { & $sync -Add $Path -Root $Root | Out-Null }
}
if (-not (Test-Path -LiteralPath $basePath)) {
    Register-VsCodeIgnore $basePath
    [void](Invoke-Git -Root $gitRoot -GitArgs @('worktree', 'add', $basePath, 'local/fast-build'))
}

# 2. update the base
$baseUpdate = 'skipped'
$fetchSkipped = $false
if (-not $SkipBaseUpdate) {
    $dirty = Get-DirtyLines $basePath
    if ($dirty.Count -gt 0) { throw "Base worktree has uncommitted changes, not updating it: $($dirty -join '; ')" }
    $f = Invoke-GitFetchCached -Root $basePath -TtlSeconds $FetchTtlSeconds -Force:$ForceFetch -AllowFail
    if ($f.Code -ne 0) { throw "fetch origin failed (use -SkipBaseUpdate to go on offline): $($f.Lines -join ' | ')" }
    $fetchSkipped = [bool]$f.Skipped
    $m = Invoke-Git -Root $basePath -GitArgs @('merge', '--no-edit', "origin/$dev") -AllowFail
    if ($m.Code -ne 0) {
        [void](Invoke-Git -Root $basePath -GitArgs @('merge', '--abort') -AllowFail)
        throw "Merging origin/$dev into local/fast-build failed and was aborted: $($m.Lines -join ' | ')"
    }
    $suffix = if ($fetchSkipped) { " (fetch cached $($f.AgeSeconds)s ago)" } else { '' }
    $baseUpdate = $(if (($m.Lines -join ' ') -match 'Already up to date') { 'already up to date' } else { 'merged origin/' + $dev }) + $suffix
}
$baseHead = (Invoke-Git -Root $basePath -GitArgs @('rev-parse', '--short', 'HEAD')).Lines -join ''
$result = [ordered]@{ ok = $true; repo = $Repo; base = $basePath; baseHead = $baseHead; baseUpdate = $baseUpdate; fetchSkipped = $fetchSkipped }
if ($BaseOnly) { $result | ConvertTo-Json; return }

# 3. task worktree
# The branch keeps the case of the task (fast-build-YT-2559); the folder is the lower-case slug (fast-build-yt-2559).
$name = "fast-build-$Task"
$taskPath = Get-BranchWorktree -GitRoot $gitRoot -Branch $name
$created = $false
$overlayRestored = 0
if ($taskPath) {
    $overlayRestored = Restore-WorkingTreeOverlay -FastBuildPath $taskPath
    $dirty = Get-DirtyLines $taskPath
    if ($dirty.Count -gt 0) { throw "Task worktree has uncommitted changes (build leftovers? discard them there, never in the task worktree): $($dirty -join '; ')" }
}
else {
    $taskPath = Join-Path $wtDir $name.ToLowerInvariant()
    if (Test-Path -LiteralPath $taskPath) { throw "Folder exists but has no worktree of branch ${name}: $taskPath" }
    Register-VsCodeIgnore $taskPath
    if (Test-Branch -GitRoot $gitRoot -Name $name) {
        [void](Invoke-Git -Root $gitRoot -GitArgs @('worktree', 'add', $taskPath, $name))
    }
    else {
        [void](Invoke-Git -Root $gitRoot -GitArgs @('worktree', 'add', '--no-track', '-b', $name, $taskPath, 'local/fast-build'))
    }
    $created = $true
}
[void](Invoke-Git -Root $taskPath -GitArgs @('config', "branch.$name.pushRemote", 'no-push-local-branch'))
$cache = @()
if ($created) { $cache = @(& (Join-Path $PSScriptRoot 'Copy-BuildCache.ps1') -From $basePath -To $taskPath) }

# 4. merges
$merged = @(); $conflicts = @()
function Merge-Into([string]$What) {
    $anc = Invoke-Git -Root $taskPath -GitArgs @('merge-base', '--is-ancestor', $What, 'HEAD') -AllowFail
    if ($anc.Code -eq 0) { return 'already contained' }
    $m = Invoke-Git -Root $taskPath -GitArgs @('merge', '--no-edit', $What) -AllowFail
    if ($m.Code -eq 0) { return 'merged' }
    $script:conflicts = @((Invoke-Git -Root $taskPath -GitArgs @('diff', '--name-only', '--diff-filter=U') -AllowFail).Lines | Where-Object { $_ })
    return 'conflict'
}
$st = Merge-Into 'local/fast-build'; $merged += "local/fast-build: $st"
if ($st -ne 'conflict' -and $TaskBranch) {
    if (-not (Test-Branch -GitRoot $gitRoot -Name $TaskBranch)) { throw "Task branch '$TaskBranch' does not exist locally in $Repo." }
    $st = Merge-Into $TaskBranch; $merged += "${TaskBranch}: $st"
}
$syncedFiles = @()
$sourceWt = $TaskWorktree
if (-not $sourceWt -and $TaskBranch) {
    $foundWt = Get-BranchWorktree -GitRoot $gitRoot -Branch $TaskBranch
    if ($foundWt -and ($foundWt -ne $taskPath) -and ($foundWt -ne $basePath)) { $sourceWt = $foundWt }
}
if ($conflicts.Count -eq 0 -and $sourceWt -and (Test-Path -LiteralPath $sourceWt)) {
    if ($NoSyncWorkingTree) {
        $d = Get-DirtyLines $sourceWt
        if ($d.Count -gt 0) { $warnings += "Task worktree has $($d.Count) uncommitted file(s); skipped syncing (-NoSyncWorkingTree)." }
    } else {
        $syncedFiles = @(Sync-WorkingTreeOverlay -SourceWorktree $sourceWt -FastBuildPath $taskPath)
    }
}

$result.ok = ($conflicts.Count -eq 0)
$result.task = $Task; $result.path = $taskPath; $result.branch = $name; $result.createdWorktree = $created
$result.overlayRestored = $overlayRestored; $result.syncedFiles = $syncedFiles
$result.cache = $cache; $result.merged = $merged; $result.conflicts = $conflicts; $result.warnings = $warnings
$result.next = if ($result.ok) { "Run dotnet build/test in $taskPath (pre-authorized by ai/rules/build-test.md)." } else { "Resolve the conflicts in $taskPath (keep both sides' intent), commit the merge, then build." }
$result | ConvertTo-Json -Depth 4
if (-not $result.ok) { exit 2 }
