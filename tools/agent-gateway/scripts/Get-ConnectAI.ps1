<#
.SYNOPSIS
  Clones ConnectAI into external/ConnectAI at the commit pinned in connectai.lock.
.DESCRIPTION
  Re-running is safe: an existing checkout is moved to the pinned commit.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$lock = @{}
Get-Content (Join-Path $root 'connectai.lock') | ForEach-Object {
    $name, $value = $_ -split '=', 2
    if ($value) { $lock[$name.Trim()] = $value.Trim() }
}

$target = Join-Path $root 'external/ConnectAI'
if (-not (Test-Path (Join-Path $target '.git'))) {
    git clone $lock.repo $target
    if ($LASTEXITCODE -ne 0) { throw 'git clone failed' }
}
git -C $target fetch origin
if ($LASTEXITCODE -ne 0) { throw 'git fetch failed' }
git -C $target checkout --detach $lock.commit
if ($LASTEXITCODE -ne 0) { throw 'git checkout failed' }
Write-Host "ConnectAI at $($lock.commit)"
