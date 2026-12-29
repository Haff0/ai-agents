<#
.SYNOPSIS
Collects everything a review must see: committed, staged, unstaged and new files since the merge base.
.DESCRIPTION
Prints one JSON line: { ok, base, files, changedLines, highRisk, fingerprint, secrets, outFile }.
fingerprint covers the changed paths and their current content, so it is the same before and after a commit
and changes when any file changes. Secret-like files are listed in `secrets` and never written to OutFile.
.EXAMPLE
pwsh -NoProfile -File ai/tools/Get-ReviewDiff.ps1 -Repo worktree/wt-<Repo>/abc-1 -Base origin/dev -OutFile <temp>/diff.patch
#>
param(
    [Parameter(Mandatory)][string]$Repo,
    [Parameter(Mandatory)][string]$Base,
    [string]$OutFile = ''
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib/LeakScan.ps1')
$gateway = Join-Path $PSScriptRoot 'git/Invoke-Git.ps1'
$repoFull = (Resolve-Path -LiteralPath $Repo).Path

function Invoke-G {
    $out = & pwsh -NoProfile -File $gateway -C $repoFull -c core.quotepath=false @args 2>$null
    if ($LASTEXITCODE -ne 0) { throw "git $($args -join ' ') failed (exit $LASTEXITCODE)" }
    @($out | ForEach-Object { "$_" })
}

try {
    $mergeBase = @(Invoke-G merge-base $Base HEAD)[0].Trim()
    $tracked = @(Invoke-G diff --name-only --no-renames $mergeBase | Where-Object { $_ })
    $untracked = @(Invoke-G ls-files --others --exclude-standard | Where-Object { $_ })
    $all = @($tracked + $untracked | Sort-Object -Unique)

    $secrets = @(Find-SecretPaths $all)
    $safe = @($all | Where-Object { -not (Find-SecretPaths @($_)) })

    $text = [Collections.Generic.List[string]]::new()
    $safeTracked = @($safe | Where-Object { $tracked -contains $_ })
    if ($safeTracked.Count -gt 0) { $text.AddRange([string[]](Invoke-G diff --no-color --no-renames $mergeBase '--' @safeTracked)) }
    foreach ($f in @($safe | Where-Object { $untracked -contains $_ })) {
        $text.Add("+++ b/$f")
        foreach ($l in @(Get-Content -LiteralPath (Join-Path $repoFull $f))) { $text.Add("+$l") }
    }
    $secrets += @(Find-SecretLines $text.ToArray())

    $changed = @($text | Where-Object { $_ -match '^[+-](?![+-]{2} )' }).Count
    $risk = [Collections.Generic.List[string]]::new()
    if ($safe -match '(?i)(auth|security|token|password|payment|webhook|permission|/jobs?/|migrations?/|entit|dtos?(/|\.cs$)|contracts?/)') { $risk.Add('sensitive path') }
    if ($text -cmatch '^[+-].*(\[Authorize|AllowAnonymous|BeginTransaction|\bdecimal\b|\block \(|SemaphoreSlim|Quantity)') { $risk.Add('sensitive code') }
    if ($changed -gt 300 -or $all.Count -gt 10) { $risk.Add('large change') }

    $parts = foreach ($f in $all) {
        $p = Join-Path $repoFull $f
        $h = if (Test-Path -LiteralPath $p -PathType Leaf) { (Get-FileHash -LiteralPath $p).Hash } else { 'deleted' }
        "$f=$h"
    }
    $bytes = [Text.Encoding]::UTF8.GetBytes((@($parts) -join "`n"))
    $fingerprint = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).Substring(0, 16).ToLowerInvariant()

    if ($OutFile) { Set-Content -LiteralPath $OutFile -Value $text -Encoding utf8 }
    [ordered]@{
        ok = $true; base = $mergeBase; files = $all; changedLines = $changed
        highRisk = @($risk); fingerprint = $fingerprint; secrets = @($secrets | Sort-Object -Unique); outFile = $OutFile
    } | ConvertTo-Json -Compress
}
catch {
    [ordered]@{ ok = $false; error = $_.Exception.Message } | ConvertTo-Json -Compress
    exit 1
}
