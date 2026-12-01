<#
.SYNOPSIS
  Prepares the Entities-only migration worktree and, with -Name, adds the EF migration (skill `add-migration`, steps 1 to 6): one command instead of six.
.DESCRIPTION
  1. Updates the base: Start-FastBuild.ps1 -BaseOnly (recreates the base worktree if needed, `fetch origin`, merges
     `origin/<devBranch>` into `local/fast-build`).
  2. Creates `worktree/wt-<Repo>/migration-<task>` on branch `migration-<Task>` (cut from `local/fast-build`, local only, push
     blocked) when it is missing; the folder is first registered with Sync-VsCodeIgnoredRepos.ps1. An existing worktree is reused.
  3. Keeps only BoApi/Entities, BoApi/Common and BoApi/Infrastructure on disk (sparse checkout).
  4. Merges `local/fast-build` and then -TaskBranch (the model change must be committed there).
  5. Writes the untracked design-time project BoApi/MigrationDesign: one IDesignTimeDbContextFactory per -Context, built from
     the source of each DbContext (constructor, namespace, usings). Target framework and EF Core version come from Entities.csproj.
  6. With -Name, runs `dotnet ef migrations add <Name>` for each -Context (output folder and namespace come from that context's
     `*_Baseline` migration) and logs to a file. Without -Name it only prints the commands.
  It never touches a database, never pushes. Stops with an error when the base or the migration worktree has uncommitted changes
  (the untracked MigrationDesign folder does not count), and with exit code 2 when a merge conflicts (the merge is left in progress;
  resolve it there, only inside the three folders) or 3 when a `dotnet ef` call fails. Prints one JSON object.
  Next: Finish-AddMigration.ps1 checks the result, commits, cherry-picks into the task worktree and removes this worktree.
.EXAMPLE
  pwsh ai-project/tools/Start-AddMigration.ps1 -Repo Stock -Task YS-12559 -TaskBranch feature/YS-12559-Add-flag -Context CustomerDbContext -Name AddFlag
  pwsh ai-project/tools/Start-AddMigration.ps1 -Repo Ticketing -Task plan-079 -TaskBranch plan/079-x -Context TransactionDbContext -Setting 'ConnectionStrings:Main=Server=.'
#>
param(
    [Parameter(Mandatory)][string]$Repo,
    [Parameter(Mandatory)][string]$Task,
    [Parameter(Mandatory)][string]$TaskBranch,
    [Parameter(Mandatory)][string[]]$Context,
    [string]$Name,
    [string[]]$Setting = @(),
    [string]$Root,
    [switch]$SkipBaseUpdate
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib/AddMigration.ps1')

$Root = Resolve-WorkspaceRoot $Root
$cfg = Get-ProjectConfig $Root
$gitRoot = Get-RepoGitRoot -Cfg $cfg -Root $Root -Repo $Repo
if ($Task -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]*$') { throw "Task must be a Jira key or kebab-case name: '$Task'" }
if ($Name -and $Name -notmatch '^[A-Za-z][A-Za-z0-9_]*$') { throw "Migration name must be a C# identifier: '$Name'" }
if (-not (Test-Branch -GitRoot $gitRoot -Name $TaskBranch)) { throw "Task branch '$TaskBranch' does not exist locally in $Repo." }
$settings = @{}
foreach ($s in $Setting) {
    $i = $s.IndexOf('=')
    if ($i -lt 1) { throw "-Setting must be Key=Value: '$s'" }
    $settings[$s.Substring(0, $i)] = $s.Substring($i + 1)
}
$Context = @($Context | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })

# 1. base
$baseArgs = @{ Repo = $Repo; BaseOnly = $true; Root = $Root; SkipBaseUpdate = $SkipBaseUpdate }
$base = (& (Join-Path $PSScriptRoot 'Start-FastBuild.ps1') @baseArgs) -join "`n" | ConvertFrom-Json

# 2. worktree
$branch = "migration-$Task"
$wtDir = Join-Path $Root (Join-Path $cfg.paths.worktreesDir "wt-$Repo")
$path = Get-BranchWorktree -GitRoot $gitRoot -Branch $branch
$created = $false
if ($path) {
    $dirty = Get-MigrationWorktreeDirty $path
    if ($dirty.Count -gt 0) { throw "Migration worktree has uncommitted changes (a half-made migration? finish it or discard it there): $($dirty -join '; ')" }
}
else {
    $path = Join-Path $wtDir $branch.ToLowerInvariant()
    if (Test-Path -LiteralPath $path) { throw "Folder exists but has no worktree of branch ${branch}: $path" }
    Register-VsCodeIgnore -Root $Root -Path $path
    $addArgs = @('worktree', 'add', '--no-checkout')
    if (Test-Branch -GitRoot $gitRoot -Name $branch) { $addArgs += @($path, $branch) }
    else { $addArgs += @('--no-track', '-b', $branch, $path, 'local/fast-build') }
    [void](Invoke-Git -Root $gitRoot -GitArgs $addArgs)
    $created = $true
}
[void](Invoke-Git -Root $path -GitArgs @('config', "branch.$branch.pushRemote", 'no-push-local-branch'))

# 3. only Entities, Common and Infrastructure on disk
[void](Invoke-Git -Root $path -GitArgs (@('sparse-checkout', 'set') + $script:MigrationSparseFolders))
if ($created) { [void](Invoke-Git -Root $path -GitArgs @('checkout', $branch)) }
foreach ($f in $script:MigrationSparseFolders) {
    if (-not (Test-Path -LiteralPath (Join-Path $path $f))) { throw "Sparse checkout did not produce $f in $path" }
}

# 4. merges
$merged = @(); $conflicts = @()
function Merge-Into([string]$What) {
    $anc = Invoke-Git -Root $path -GitArgs @('merge-base', '--is-ancestor', $What, 'HEAD') -AllowFail
    if ($anc.Code -eq 0) { return 'already contained' }
    $m = Invoke-Git -Root $path -GitArgs @('merge', '--no-edit', $What) -AllowFail
    if ($m.Code -eq 0) { return 'merged' }
    $script:conflicts = @((Invoke-Git -Root $path -GitArgs @('diff', '--name-only', '--diff-filter=U') -AllowFail).Lines | Where-Object { $_ })
    return 'conflict'
}
$st = Merge-Into 'local/fast-build'; $merged += "local/fast-build: $st"
if ($st -ne 'conflict') { $st = Merge-Into $TaskBranch; $merged += "${TaskBranch}: $st" }
if ($st -eq 'conflict') {
    $outside = @($conflicts | Where-Object { $f = $_; -not ($script:MigrationSparseFolders | Where-Object { $f.StartsWith("$_/") }) })
    [ordered]@{
        ok = $false; repo = $Repo; task = $Task; path = $path; branch = $branch; merged = $merged; conflicts = $conflicts
        next = if ($outside.Count -gt 0) { "Conflict outside the three folders ($($outside -join ', ')): stop and tell the user." } else { "Resolve the conflicts in $path (keep both sides' intent), commit the merge, then run this script again." }
    } | ConvertTo-Json -Depth 4
    exit 2
}

# 5. design-time project
$all = @(Get-DbContexts $path)
$wanted = @()
foreach ($c in $Context) {
    $hit = @($all | Where-Object { $_.Name -eq $c })
    if ($hit.Count -eq 0) { throw "DbContext '$c' not found in $Repo Entities. Found: $(($all | ForEach-Object Name | Sort-Object -Unique) -join ', ')" }
    $wanted += $hit[0]
}
$baseline = Get-BaselineInfo $path
foreach ($c in $Context) {
    if (-not $baseline.ContainsKey($c)) { throw "No *_Baseline migration for $c in $path. The base branch must hold one per DbContext (skill fast-build, 'Create or recreate the base')." }
}
$design = New-MigrationDesignProject -Worktree $path -Contexts $wanted -Settings $settings

# 6. migrations
$efProject = Join-Path $path 'BoApi/Entities/Entities.csproj'
$efStartup = Join-Path $design 'MigrationDesign.csproj'
$commands = @(); $runs = @()
foreach ($c in $Context) {
    $b = $baseline[$c]
    $efArgs = @('ef', 'migrations', 'add', $(if ($Name) { $Name } else { '<Name>' }), '--context', $c, '--project', $efProject,
        '--startup-project', $efStartup, '--output-dir', $b.OutputDir, '--namespace', $b.Namespace)
    $commands += "dotnet $($efArgs -join ' ')"
}
$exit = 0
if ($Name) {
    & dotnet ef --version *> $null
    if ($LASTEXITCODE -ne 0) { throw 'dotnet-ef is not installed (dotnet tool install --global dotnet-ef needs the user''s permission).' }
    $logDir = if ($env:CLAUDE_JOB_DIR) { Join-Path $env:CLAUDE_JOB_DIR 'tmp' } else { [IO.Path]::GetTempPath() }
    [void][IO.Directory]::CreateDirectory($logDir)
    Push-Location $path
    try {
        foreach ($c in $Context) {
            $b = $baseline[$c]
            $log = Join-Path $logDir "add-migration-$Repo-$Task-$c.log"
            & dotnet ef migrations add $Name --context $c --project $efProject --startup-project $efStartup --output-dir $b.OutputDir --namespace $b.Namespace *> $log
            $code = $LASTEXITCODE
            $runs += [ordered]@{ context = $c; exit = $code; log = $log; tail = @(Get-Content -LiteralPath $log -Tail 6) }
            if ($code -ne 0) { $exit = 3; break }
        }
    }
    finally { Pop-Location }
}

$result = [ordered]@{
    ok = ($exit -eq 0); repo = $Repo; task = $Task; path = $path; branch = $branch; createdWorktree = $created
    baseHead = $base.baseHead; baseUpdate = $base.baseUpdate; merged = $merged; designProject = $design
    contexts = $Context; commands = $commands; runs = $runs
    next = if (-not $Name) { "Run the commands (replace <Name>), or run this script again with -Name <Name>. Then Finish-AddMigration.ps1." }
    elseif ($exit -ne 0) { "dotnet ef failed, read the log of the failing context. Fix the cause and run this script again; nothing was committed." }
    else { "Run Finish-AddMigration.ps1 -Repo $Repo -Task $Task -TaskBranch $TaskBranch -Name $Name -Message '<one-line commit message>'" }
}
$result | ConvertTo-Json -Depth 5
if ($exit -ne 0) { exit $exit }
