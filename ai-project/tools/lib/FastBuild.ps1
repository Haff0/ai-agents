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

function Get-FastBuildOverlayDir {
    # Stores working-tree overlay metadata and backups inside the fast-build worktree's own gitdir so `git status` stays unaware of it.
    param([Parameter(Mandatory)][string]$FastBuildPath)
    $gitDir = ((Invoke-Git -Root $FastBuildPath -GitArgs @('rev-parse', '--path-format=absolute', '--git-dir')).Lines -join '').Trim()
    if (-not $gitDir) { throw "Cannot resolve git-dir for fast-build worktree: $FastBuildPath" }
    return (Join-Path ($gitDir.Replace('/', [IO.Path]::DirectorySeparatorChar)) 'fast-build-overlay')
}

function Restore-WorkingTreeOverlay {
    # Undoes only files previously overlaid by Sync-WorkingTreeOverlay in $FastBuildPath, leaving any unrelated edits intact.
    param([Parameter(Mandatory)][string]$FastBuildPath)
    $overlayDir = Get-FastBuildOverlayDir -FastBuildPath $FastBuildPath
    $manifestPath = Join-Path $overlayDir 'manifest.json'
    if (-not (Test-Path -LiteralPath $manifestPath)) { return 0 }

    $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $rootFull = [IO.Path]::GetFullPath($FastBuildPath).TrimEnd('\', '/')
    $count = 0
    foreach ($entry in @($manifest.entries)) {
        if (-not $entry -or -not $entry.relPath) { continue }
        $dst = Join-Path $FastBuildPath ($entry.relPath.Replace('/', [IO.Path]::DirectorySeparatorChar))
        if ($entry.action -eq 'added') {
            if (Test-Path -LiteralPath $dst) { Remove-Item -LiteralPath $dst -Force }
            $parent = Split-Path -Parent $dst
            while ($parent -and ([IO.Path]::GetFullPath($parent).TrimEnd('\', '/') -ne $rootFull)) {
                if ((Test-Path -LiteralPath $parent) -and (@(Get-ChildItem -LiteralPath $parent -Force).Count -eq 0)) {
                    Remove-Item -LiteralPath $parent -Force
                    $parent = Split-Path -Parent $parent
                } else { break }
            }
            $count++
        } elseif ($entry.action -in @('copied', 'deleted')) {
            $bak = Join-Path $overlayDir $entry.backup
            if (-not (Test-Path -LiteralPath $bak)) { throw "Missing fast-build overlay backup '$bak' for '$($entry.relPath)'." }
            $parent = Split-Path -Parent $dst
            if ($parent -and -not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
            Copy-Item -LiteralPath $bak -Destination $dst -Force
            $count++
        }
    }
    Remove-Item -LiteralPath $overlayDir -Recurse -Force
    return $count
}

function Sync-WorkingTreeOverlay {
    # Copies uncommitted changes (modified, added, renamed, deleted) from $SourceWorktree into $FastBuildPath
    # without touching $SourceWorktree and without needing git apply or a commit on the task branch.
    param(
        [Parameter(Mandatory)][string]$SourceWorktree,
        [Parameter(Mandatory)][string]$FastBuildPath
    )
    $lines = @((Invoke-Git -Root $SourceWorktree -GitArgs @('-c', 'core.quotepath=false', 'status', '--porcelain=v1', '-uall')).Lines | Where-Object { $_ -and $_.Length -ge 4 })
    if ($lines.Count -eq 0) { return @() }

    $ops = [System.Collections.Generic.List[pscustomobject]]::new()
    $seen = @{}
    function Add-Op([string]$Rel, [string]$Op) {
        $norm = ($Rel.Trim('"').Replace('\', '/')).TrimStart('/')
        if (-not $norm) { return }
        if ($norm -match '^(?:\.vscode/|BoApi/BoApi/BoApi\.xml$)') { return }
        $seen[$norm] = $Op
    }
    foreach ($l in $lines) {
        $x = $l.Substring(0, 1)
        $y = $l.Substring(1, 1)
        $rest = $l.Substring(3)
        if (($x -in @('R', 'C') -or $y -in @('R', 'C')) -and $rest -like '* -> *') {
            $parts = $rest -split ' -> ', 2
            if ($x -eq 'R' -or $y -eq 'R') { Add-Op $parts[0] 'delete' }
            Add-Op $parts[1] 'copy'
        } elseif ($x -eq 'D' -or $y -eq 'D') {
            Add-Op $rest 'delete'
        } else {
            Add-Op $rest 'copy'
        }
    }
    foreach ($k in ($seen.Keys | Sort-Object)) {
        $ops.Add([pscustomobject]@{ Rel = $k; Op = $seen[$k] })
    }
    if ($ops.Count -eq 0) { return @() }

    $overlayDir = Get-FastBuildOverlayDir -FastBuildPath $FastBuildPath
    $backupDir = Join-Path $overlayDir 'backups'
    if (Test-Path -LiteralPath $overlayDir) { Remove-Item -LiteralPath $overlayDir -Recurse -Force }
    New-Item -ItemType Directory -Path $backupDir -Force | Out-Null

    $entries = [System.Collections.Generic.List[pscustomobject]]::new()
    $synced = [System.Collections.Generic.List[string]]::new()
    $idx = 0
    foreach ($item in $ops) {
        $relOs = $item.Rel.Replace('/', [IO.Path]::DirectorySeparatorChar)
        $src = Join-Path $SourceWorktree $relOs
        $dst = Join-Path $FastBuildPath $relOs
        if ($item.Op -eq 'delete') {
            if (Test-Path -LiteralPath $dst -PathType Leaf) {
                $idx++
                $bakRel = "backups/$idx.bak"
                Copy-Item -LiteralPath $dst -Destination (Join-Path $overlayDir $bakRel) -Force
                Remove-Item -LiteralPath $dst -Force
                $entries.Add([pscustomobject]@{ relPath = $item.Rel; action = 'deleted'; backup = $bakRel })
                $synced.Add("D $($item.Rel)")
            }
            continue
        }
        if (-not (Test-Path -LiteralPath $src -PathType Leaf)) { continue }
        $parent = Split-Path -Parent $dst
        if ($parent -and -not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
        if (Test-Path -LiteralPath $dst -PathType Leaf) {
            $idx++
            $bakRel = "backups/$idx.bak"
            Copy-Item -LiteralPath $dst -Destination (Join-Path $overlayDir $bakRel) -Force
            Copy-Item -LiteralPath $src -Destination $dst -Force
            $entries.Add([pscustomobject]@{ relPath = $item.Rel; action = 'copied'; backup = $bakRel })
            $synced.Add("M $($item.Rel)")
        } else {
            Copy-Item -LiteralPath $src -Destination $dst -Force
            $entries.Add([pscustomobject]@{ relPath = $item.Rel; action = 'added'; backup = $null })
            $synced.Add("A $($item.Rel)")
        }
    }

    if ($entries.Count -eq 0) {
        Remove-Item -LiteralPath $overlayDir -Recurse -Force
        return @()
    }
    $manifest = [pscustomobject]@{
        sourceWorktree = $SourceWorktree
        syncedAt       = [DateTime]::UtcNow.ToString('o')
        entries        = $entries.ToArray()
    }
    Write-TextFile -Path (Join-Path $overlayDir 'manifest.json') -Text ($manifest | ConvertTo-Json -Depth 4)
    return $synced.ToArray()
}

function Get-FastBuildStampPath {
    param([Parameter(Mandatory)][string]$FastBuildPath)
    $gitDir = ((Invoke-Git -Root $FastBuildPath -GitArgs @('rev-parse', '--path-format=absolute', '--git-dir')).Lines -join '').Trim()
    if (-not $gitDir) { throw "Cannot resolve git-dir for fast-build worktree: $FastBuildPath" }
    return (Join-Path ($gitDir.Replace('/', [IO.Path]::DirectorySeparatorChar)) 'last-build-stamp.json')
}

function Get-FastBuildFingerprint {
    # Deterministic SHA-256 of the effective working tree relative to local/fast-build.
    # Produces the exact same hash whether task edits are overlaid uncommitted (Step 5) or committed on the task branch (Step 6).
    param(
        [Parameter(Mandatory)][string]$FastBuildPath,
        [string]$Project = 'BoApi/BoApi/BoApi.csproj'
    )
    $baseHead = ((Invoke-Git -Root $FastBuildPath -GitArgs @('rev-parse', 'local/fast-build')).Lines -join '').Trim()
    $diffFiles = @((Invoke-Git -Root $FastBuildPath -GitArgs @('-c', 'core.quotepath=false', 'diff', '--name-only', 'local/fast-build')).Lines | Where-Object { $_ })
    $untracked = @((Invoke-Git -Root $FastBuildPath -GitArgs @('-c', 'core.quotepath=false', 'ls-files', '--others', '--exclude-standard')).Lines | Where-Object { $_ })

    $allPaths = @($diffFiles + $untracked | ForEach-Object { ($_.Trim('"').Replace('\', '/')).TrimStart('/') } |
        Where-Object { $_ -and $_ -notmatch '^(?:\.vscode/|BoApi/BoApi/BoApi\.xml$)' -and $_ -notmatch '(^|/)(bin|obj)/' } |
        Sort-Object -Unique)

    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $sb = [System.Text.StringBuilder]::new()
        [void]$sb.AppendLine("base=$baseHead")
        [void]$sb.AppendLine("project=$Project")
        foreach ($rel in $allPaths) {
            $full = Join-Path $FastBuildPath ($rel.Replace('/', [IO.Path]::DirectorySeparatorChar))
            if (Test-Path -LiteralPath $full -PathType Leaf) {
                $stream = [IO.File]::OpenRead($full)
                try { $h = ([BitConverter]::ToString($sha.ComputeHash($stream)) -replace '-', '').ToLowerInvariant() }
                finally { $stream.Dispose() }
                [void]$sb.AppendLine("$rel|$h")
            } else {
                [void]$sb.AppendLine("$rel|DELETED")
            }
        }
        $bytes = [Text.Encoding]::UTF8.GetBytes($sb.ToString())
        return ([BitConverter]::ToString($sha.ComputeHash($bytes)) -replace '-', '').ToLowerInvariant()
    } finally {
        $sha.Dispose()
    }
}

function Get-FastBuildStamp {
    param([Parameter(Mandatory)][string]$FastBuildPath)
    $p = Get-FastBuildStampPath -FastBuildPath $FastBuildPath
    if (-not (Test-Path -LiteralPath $p -PathType Leaf)) { return $null }
    try { return (Get-Content -LiteralPath $p -Raw -Encoding UTF8 | ConvertFrom-Json) } catch { return $null }
}

function Save-FastBuildStamp {
    param(
        [Parameter(Mandatory)][string]$FastBuildPath,
        [Parameter(Mandatory)][string]$Fingerprint,
        [Parameter(Mandatory)][string]$Project,
        [Parameter(Mandatory)][int]$ExitCode,
        [string[]]$Summary = @()
    )
    $p = Get-FastBuildStampPath -FastBuildPath $FastBuildPath
    $stamp = [pscustomobject]@{
        fingerprint = $Fingerprint
        project     = $Project
        exitCode    = $ExitCode
        builtAt     = [DateTime]::UtcNow.ToString('o')
        summary     = @($Summary)
    }
    Write-TextFile -Path $p -Text ($stamp | ConvertTo-Json -Depth 4)
}
