# Shared helpers of Start-FastBuild.ps1 and Stop-FastBuild.ps1 (the `fast-build` skill). Dot-source only.
. (Join-Path $PSScriptRoot '../../../ai/tools/lib/Common.ps1')

function Resolve-WorkspaceRoot {
    # The workspace root is the checkout that holds src/ and worktree/. A root-repo worktree (for example an `ai/<name>`
    # branch under worktree/wt-<project>/) has neither, so fall back to the main checkout that owns it.
    param([string]$Root)
    $r = Get-RepoRoot $Root
    $cfg = Get-ProjectConfig $r
    # An empty src/ folder is not enough (the root repo tracks one): look for a real repo inside it.
    $hasRepos = { param($d) @($cfg.repos | Where-Object { Test-Path -LiteralPath (Join-Path $d (Join-Path $cfg.paths.reposDir "$_/.git")) }).Count -gt 0 }
    if (& $hasRepos $r) { return $r }
    $common = (Invoke-GatedGit -Root $r -GitArgs 'rev-parse', '--path-format=absolute', '--git-common-dir' 2>$null)
    if ($LASTEXITCODE -eq 0 -and $common) {
        $main = Split-Path -Parent ([string]$common).Trim().Replace('/', [IO.Path]::DirectorySeparatorChar)
        if (& $hasRepos $main) { return $main }
    }
    throw "Cannot find the workspace root (no repo under '$($cfg.paths.reposDir)' in '$r' or its main checkout). Pass -Root."
}

function Get-BranchWorktree {
    # Path of the worktree that has <Branch> checked out, or $null. Looks it up instead of guessing the folder name.
    param([Parameter(Mandatory)][string]$GitRoot, [Parameter(Mandatory)][string]$Branch)
    $cur = $null
    foreach ($l in (Invoke-Git -Root $GitRoot -GitArgs @('worktree', 'list', '--porcelain')).Lines) {
        if ($l -like 'worktree *') { $cur = $l.Substring(9).Replace('/', [IO.Path]::DirectorySeparatorChar) }
        elseif ($l -eq "branch refs/heads/$Branch") { return $cur }
    }
    return $null
}

function Test-Branch {
    param([Parameter(Mandatory)][string]$GitRoot, [Parameter(Mandatory)][string]$Name)
    return ((Invoke-Git -Root $GitRoot -GitArgs @('rev-parse', '--verify', '--quiet', "refs/heads/$Name") -AllowFail).Code -eq 0)
}

function Get-DirtyLines {
    param([Parameter(Mandatory)][string]$Path)
    return @((Invoke-Git -Root $Path -GitArgs @('status', '--short')).Lines | Where-Object { $_ })
}

function Get-UniqueCommits {
    # Commits on <Branch> that are neither on <TaskBranch> nor on the base. The third argument of `git cherry` is the
    # limit: without it every commit of local/fast-build (the baseline) would be reported as unique.
    param([Parameter(Mandatory)][string]$GitRoot, [Parameter(Mandatory)][string]$TaskBranch, [Parameter(Mandatory)][string]$Branch)
    $lines = (Invoke-Git -Root $GitRoot -GitArgs @('cherry', $TaskBranch, $Branch, 'local/fast-build')).Lines | Where-Object { $_ -like '+ *' }
    return @($lines | ForEach-Object {
        $sha = ($_ -replace '^\+\s*', '').Trim()
        (Invoke-Git -Root $GitRoot -GitArgs @('log', '-1', '--format=%h %s', $sha)).Lines -join ''
    })
}
