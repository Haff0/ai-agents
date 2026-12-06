<#
.SYNOPSIS
Checks that a commit is already on the remote base before an isolated worktree is opened from it.

.DESCRIPTION
An isolated subagent worktree is cut from origin/main (the remote base). A commit that only exists locally is missing there,
and the subagent turn is wasted (plan 082, Phase 8). Run this first. Uses `merge-base --is-ancestor` through
ai/tools/git/Invoke-Git.ps1; it does not fetch, so it reads the remote-tracking ref as of the last fetch or push.

Prints one JSON line { ready, commit, base, hint }. Exit 0 when the commit is on the base, 1 when it is not (hint holds the
push command to run first), 2 for a usage or git error.

.PARAMETER Commit
Commit-ish (sha, branch, HEAD) that the isolated worktree needs.
.PARAMETER Repo
Repository directory. Default: the workspace root.
.PARAMETER Base
Remote base ref. Default: origin/main.
#>
param(
    [Parameter(Mandatory)][string]$Commit,
    [string]$Repo = '',
    [string]$Base = 'origin/main'
)

$ErrorActionPreference = 'Stop'
$gateway = Join-Path $PSScriptRoot 'git/Invoke-Git.ps1'
$repoDir = if ($Repo) { [IO.Path]::GetFullPath($Repo) } else { [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..')) }

function Invoke-G {
    param([string[]]$GitArgs)
    $out = & pwsh -NoProfile -File $gateway -C $repoDir @GitArgs 2>&1
    return @{ Code = $LASTEXITCODE; Lines = @($out | ForEach-Object { "$_" } | Where-Object { $_ -ne '' }) }
}

function Write-Out {
    param([bool]$Ready, [string]$Sha, [string]$Hint, [int]$Code)
    Write-Output ([ordered]@{ ready = $Ready; commit = $Sha; base = $Base; hint = $Hint } | ConvertTo-Json -Compress)
    exit $Code
}

$sha = Invoke-G @('rev-parse', '--verify', '--quiet', "$Commit^{commit}")
if ($sha.Code -ne 0 -or $sha.Lines.Count -eq 0) { Write-Out $false $Commit "commit '$Commit' not found in $repoDir" 2 }
$full = $sha.Lines[0].Trim()

$baseRef = Invoke-G @('rev-parse', '--verify', '--quiet', "$Base^{commit}")
if ($baseRef.Code -ne 0) { Write-Out $false $full "base '$Base' not found; fetch origin first" 2 }

$anc = Invoke-G @('merge-base', '--is-ancestor', $full, $Base)
if ($anc.Code -eq 0) { Write-Out $true $full '' 0 }
if ($anc.Code -ne 1) { Write-Out $false $full "merge-base failed: $($anc.Lines -join ' ')" 2 }

$branch = (Invoke-G @('branch', '--show-current')).Lines | Select-Object -First 1
if (-not $branch) { $branch = '<branch>' }
$push = "pwsh -NoProfile -File $gateway -C $repoDir push origin $($branch.Trim())"
Write-Out $false $full "commit is not on $Base; push it first: $push (or ask the user), then open the isolated worktree" 1
