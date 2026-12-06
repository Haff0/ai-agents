<#
.SYNOPSIS
  Clones ConnectAI into external/ConnectAI at the commit pinned in connectai.lock.
.DESCRIPTION
  Re-running is safe: an existing checkout is moved to the pinned commit.
  Git runs through the workspace git gateway (Invoke-GatedGit), never directly (ai/rules/git-gateway.md).
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $root '..\git\lib\GitGateway.ps1')   # Invoke-GatedGit
$lock = @{}
Get-Content (Join-Path $root 'connectai.lock') | ForEach-Object {
    $name, $value = $_ -split '=', 2
    if ($value) { $lock[$name.Trim()] = $value.Trim() }
}

$target = Join-Path $root 'external/ConnectAI'
if (-not (Test-Path (Join-Path $target '.git'))) {
    Invoke-GatedGit -GitArgs 'clone', $lock.repo, $target
    if ($LASTEXITCODE -ne 0) { throw 'git clone failed' }
}
Invoke-GatedGit -Root $target -GitArgs 'fetch', 'origin'
if ($LASTEXITCODE -ne 0) { throw 'git fetch failed' }
Invoke-GatedGit -Root $target -GitArgs 'checkout', '--detach', $lock.commit
if ($LASTEXITCODE -ne 0) { throw 'git checkout failed' }
Write-Host "ConnectAI at $($lock.commit)"
