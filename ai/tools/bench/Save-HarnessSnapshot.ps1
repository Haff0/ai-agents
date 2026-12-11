# Saves a copy of the AI harness (rules, skills, hooks, settings) as a named variant for Invoke-HarnessBench.ps1.
#
#   pwsh -NoProfile -File ai/tools/bench/Save-HarnessSnapshot.ps1 -Name current
#   pwsh -NoProfile -File ai/tools/bench/Save-HarnessSnapshot.ps1 -Name before-trim -FromDir <folder with an old harness>
#
# An old harness from the root repo history: export it first (git archive <ref> | tar -x -C <folder>, which is a
# Git action on the root repo, so the user must ask for it with the word "ai"), then pass that folder as -FromDir.
# Prints one JSON line: ok, name, path, files.

param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9._-]+$')][string]$Name,
    [string]$FromDir,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BenchCommon.ps1')

$ws = Get-BenchWorkspace
if (-not $FromDir) { $FromDir = $ws }
$FromDir = (Resolve-Path $FromDir).Path
$dest = Join-Path (Get-BenchHome) "harness/$Name"

if (Test-Path $dest) {
    if (-not $Force) { Write-BenchJson @{ ok = $false; error = "snapshot '$Name' exists; pass -Force to replace it" }; exit 1 }
    Remove-Item $dest -Recurse -Force
}
New-Item -ItemType Directory -Force $dest | Out-Null

foreach ($item in $script:HarnessItems) {
    $src = Join-Path $FromDir $item
    if (-not (Test-Path $src)) { continue }
    $target = Join-Path $dest $item
    if (Test-Path $src -PathType Leaf) {
        New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
        Copy-Item $src $target -Force
        continue
    }
    robocopy $src $target /E /NFL /NDL /NJH /NJS /NP /XD node_modules bin obj logs .git dist /XF *.log | Out-Null
    if ($LASTEXITCODE -ge 8) { Write-BenchJson @{ ok = $false; error = "robocopy failed for $item (exit $LASTEXITCODE)" }; exit 1 }
}

$count = @(Get-ChildItem $dest -Recurse -File).Count
Write-BenchJson @{ ok = $true; name = $Name; path = $dest; files = $count }
