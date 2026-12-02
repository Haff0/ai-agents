<#
.SYNOPSIS
  Copies the bin/ and obj/ folders of the fast-build base worktree into a new fast-build task worktree, or marks the base cache as fresh.
.DESCRIPTION
  Part of the `fast-build` skill. A new worktree has no bin/ or obj/, so its first build compiles and restores everything.
  Copying them from the built base worktree (`local/fast-build`) makes that first build incremental.
  Timestamps are kept on purpose: the sources of the new worktree are newer than the copied outputs, so MSBuild never
  treats a stale output as up to date. Do not "touch" the copied files.
  -Mark records the base HEAD in the base worktree's git dir, after a successful build of the base. Copy mode compares it
  with the current base HEAD and prints whether the cache is fresh or stale; it copies either way.
.EXAMPLE
  pwsh ai-project/tools/Copy-BuildCache.ps1 -From <base-worktree> -To <fast-build-task-worktree>
  pwsh ai-project/tools/Copy-BuildCache.ps1 -From <base-worktree> -Mark
#>
param(
    [Parameter(Mandatory)][string]$From,
    [string]$To,
    [switch]$Mark,
    [switch]$ForceCopy
)
$ErrorActionPreference = 'Stop'

$From = (Resolve-Path -LiteralPath $From).Path.TrimEnd('\')
. (Join-Path $PSScriptRoot '../../ai/tools/git/lib/GitGateway.ps1')
$gitDir = ([string](Invoke-GatedGit -Root $From -GitArgs 'rev-parse', '--absolute-git-dir')).Trim()
$head = ([string](Invoke-GatedGit -Root $From -GitArgs 'rev-parse', 'HEAD')).Trim()
$markerFile = Join-Path $gitDir 'fast-build-cache-head'

if ($Mark) {
    Set-Content -LiteralPath $markerFile -Value $head -NoNewline
    "marked: base cache built at $head"
    return
}
if (-not $To) { throw 'Pass -To <worktree> (or -Mark).' }
$To = (Resolve-Path -LiteralPath $To).Path.TrimEnd('\')

$built = if (Test-Path -LiteralPath $markerFile) { (Get-Content -LiteralPath $markerFile -Raw).Trim() } else { '' }
if ($built -eq $head) { "cache is fresh (built at base HEAD $head)" }
elseif ($built) { "cache is STALE: built at $built, base HEAD is $head. Build the base first, then run with -Mark." }
else { 'cache has no marker: it was never built through this skill. Build the base, then run with -Mark.' }

if ((-not $built -or $built -ne $head) -and -not $ForceCopy) {
    'skipped copying stale/unmarked cache (pass -ForceCopy to copy anyway)'
    return
}

$projects = Get-ChildItem -LiteralPath $From -Recurse -Filter *.csproj -File |
    Where-Object { $_.FullName -notmatch '\\(bin|obj|node_modules)\\' }
$copied = 0
foreach ($p in $projects) {
    $rel = $p.DirectoryName.Substring($From.Length)
    $dest = "$To$rel"
    if (-not (Test-Path -LiteralPath $dest)) { continue }
    foreach ($leaf in 'bin', 'obj') {
        $src = Join-Path $p.DirectoryName $leaf
        if (-not (Test-Path -LiteralPath $src)) { continue }
        & robocopy $src (Join-Path $dest $leaf) /E /MT:8 /COPY:DAT /DCOPY:DAT /NFL /NDL /NJH /NJS /NP /R:1 /W:1 | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE) for $src" }
        $copied++
    }
}
$global:LASTEXITCODE = 0
"copied $copied bin/obj folders from $From to $To"
