<#
.SYNOPSIS
  Syncs libs/ConnectAI (vendored in this repo) back to the upstream repo Haff0/ConnectAI (plan 041).

.DESCRIPTION
  libs/ConnectAI maps to the ROOT of the upstream repo (upstream has AiClient.cs, ConnectAI.sln... at its root).
  libs/ConnectAI.Tests maps to <upstream>/ConnectAI.Tests.

  Modes:
    -DryRun   List files that differ from the upstream checkout. Changes nothing.
    -Check    Compare the vendored tree with the upstream commit recorded in libs/ConnectAI/README.md
              (line "Synced-Commit: <sha>"). Exit 1 when they differ (edit not pushed back yet).
    (default) Copy the tree into the upstream checkout on a new branch and commit with the Hrm commit reference.
              Opening the PR is left to the operator (gh pr create) - this script never pushes.

  Not using git subtree: the two histories share no root.

.EXAMPLE
  pwsh scripts/connectai-sync.ps1 -DryRun
  pwsh scripts/connectai-sync.ps1 -UpstreamPath ../ConnectAI -Branch sync/plan-041-phase-1
  pwsh scripts/connectai-sync.ps1 -Check
#>
[CmdletBinding()]
param(
    [string]$UpstreamPath,
    [string]$UpstreamUrl = 'https://github.com/Haff0/ConnectAI.git',
    [string]$Branch,
    [switch]$DryRun,
    [switch]$Check
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) '..')).Path
if (-not $UpstreamPath) { $UpstreamPath = Join-Path $repoRoot '..\ConnectAI' }
$excluded = @('bin', 'obj', '.vs')
# Top-level upstream entries that are not vendored here: never reported or deleted.
$upstreamOnly = @('README.md', '.gitignore', '.github', 'ConnectAI.sln', 'ConnectAI.News', 'ConnectAI.Tests', 'LICENSE')

# Source folder (vendored) -> relative folder in upstream.
$mappings = @(
    @{ Source = Join-Path $repoRoot 'libs\ConnectAI'; Target = '' },
    @{ Source = Join-Path $repoRoot 'libs\ConnectAI.Tests'; Target = 'ConnectAI.Tests' }
)

function Get-TreeHashes([string]$root) {
    $map = @{}
    if (-not (Test-Path $root)) { return $map }
    Get-ChildItem -Path $root -Recurse -File -Force | Where-Object {
        $rel = $_.FullName.Substring($root.Length).TrimStart('\', '/')
        -not (($rel -split '[\\/]') | Where-Object { $excluded -contains $_ } | Select-Object -First 1) -and
        -not ($rel.StartsWith('.git\') -or $rel.StartsWith('.git/'))
    } | ForEach-Object {
        $rel = $_.FullName.Substring($root.Length).TrimStart('\', '/').Replace('\', '/')
        $map[$rel] = (Get-FileHash -Algorithm SHA256 -Path $_.FullName).Hash
    }
    return $map
}

function Compare-ToUpstream([string]$upstreamRoot) {
    $diff = New-Object System.Collections.Generic.List[string]
    foreach ($m in $mappings) {
        $local = Get-TreeHashes $m.Source
        $remoteRoot = if ($m.Target) { Join-Path $upstreamRoot $m.Target } else { $upstreamRoot }
        $remote = Get-TreeHashes $remoteRoot
        # Upstream-only files at the root (sln, .git, LICENSE...) are not drift when Target is root.
        foreach ($k in $local.Keys) {
            if (-not $m.Target -and $k -eq 'README.md') { continue } # carries Synced-Commit itself
            $path = if ($m.Target) { "$($m.Target)/$k" } else { $k }
            if (-not $remote.ContainsKey($k)) { $diff.Add("A  $path") }
            elseif ($remote[$k] -ne $local[$k]) { $diff.Add("M  $path") }
        }
        foreach ($k in $remote.Keys) {
            if ($local.ContainsKey($k)) { continue }
            if (-not $m.Target -and ($upstreamOnly -contains (($k -split '/')[0]))) { continue }
            $path = if ($m.Target) { "$($m.Target)/$k" } else { $k }
            $diff.Add("D  $path")
        }
    }
    return $diff
}

if ($Check) {
    $readme = Join-Path $repoRoot 'libs\ConnectAI\README.md'
    $line = Select-String -Path $readme -Pattern '^Synced-Commit:\s*([0-9a-f]{7,40})' | Select-Object -First 1
    if (-not $line) { Write-Error 'libs/ConnectAI/README.md has no "Synced-Commit: <sha>" line.'; exit 2 }
    $sha = $line.Matches[0].Groups[1].Value
    $tmp = Join-Path ([IO.Path]::GetTempPath()) ("connectai-check-" + [guid]::NewGuid().ToString('N'))
    git clone --quiet $UpstreamUrl $tmp
    if ($LASTEXITCODE -ne 0) { Write-Error 'Cannot clone upstream.'; exit 2 }
    try {
        git -C $tmp checkout --quiet $sha
        if ($LASTEXITCODE -ne 0) { Write-Error "Upstream has no commit $sha."; exit 2 }
        $diff = Compare-ToUpstream $tmp
    } finally { Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue }
    if ($diff.Count -gt 0) {
        Write-Host "libs/ConnectAI differs from upstream $sha ($($diff.Count) files) - push the change back to Haff0/ConnectAI:"
        $diff | ForEach-Object { Write-Host "  $_" }
        exit 1
    }
    Write-Host "libs/ConnectAI matches upstream $sha."
    exit 0
}

if (-not (Test-Path (Join-Path $UpstreamPath '.git'))) { throw "Upstream checkout not found at '$UpstreamPath'. Clone $UpstreamUrl there or pass -UpstreamPath." }
$UpstreamPath = (Resolve-Path $UpstreamPath).Path
$diff = Compare-ToUpstream $UpstreamPath

if ($DryRun) {
    if ($diff.Count -eq 0) { Write-Host 'No differences from the upstream checkout.' } else { $diff | ForEach-Object { Write-Host $_ } }
    exit 0
}

if ($diff.Count -eq 0) { Write-Host 'Nothing to sync.'; exit 0 }
if (-not $Branch) { $Branch = 'sync/hrm-' + (git -C $repoRoot rev-parse --short HEAD) }
$hrmCommit = git -C $repoRoot rev-parse --short HEAD
git -C $UpstreamPath checkout -B $Branch
foreach ($m in $mappings) {
    $dest = if ($m.Target) { Join-Path $UpstreamPath $m.Target } else { $UpstreamPath }
    if (-not (Test-Path $m.Source)) { continue }
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    Get-ChildItem -Path $m.Source -Recurse -File -Force | Where-Object {
        $rel = $_.FullName.Substring($m.Source.Length).TrimStart('\', '/')
        -not (($rel -split '[\\/]') | Where-Object { $excluded -contains $_ } | Select-Object -First 1)
    } | ForEach-Object {
        $rel = $_.FullName.Substring($m.Source.Length).TrimStart('\', '/')
        $to = Join-Path $dest $rel
        New-Item -ItemType Directory -Force -Path (Split-Path $to) | Out-Null
        Copy-Item $_.FullName $to -Force
    }
}
foreach ($d in ($diff | Where-Object { $_.StartsWith('D  ') })) { Remove-Item -Force (Join-Path $UpstreamPath $d.Substring(3)) }
git -C $UpstreamPath add -A
git -C $UpstreamPath commit -m "sync: libs/ConnectAI from AI-Tool-Management $hrmCommit (plan 041)"
Write-Host "Committed on branch '$Branch' in $UpstreamPath. Push and open the PR yourself; then record the merged commit in libs/ConnectAI/README.md (Synced-Commit)."
