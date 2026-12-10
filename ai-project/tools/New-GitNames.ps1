<#
.SYNOPSIS
  Builds the branch name, commit message and PR title for a Jira task from the git-conventions skill.
.DESCRIPTION
  Pure formatting, no Jira calls. Facts that must come from Jira (issue type of the task above, links) are inputs.
    Branch: <type>/[<target>-]<KEY>[-<PTYPE>-<PKEY>]-<Short-description>
    Commit: <type>[(<target>)]: <KEY> [(<PTYPE> <PKEY>)] <short description>   (max 72 chars; PR title = commit subject)
    Related: line only when -Related is given, after one blank line. No attribution lines are ever added.
  Fails (exit 1) on an unknown type, a subject longer than 72 characters, or a branch named exactly <type>/<KEY>.
.EXAMPLE
  pwsh -NoProfile -File ai-project/tools/New-GitNames.ps1 -Type bugfix -Key YS-101 -ParentType Story -ParentKey YS-100 `
    -BranchDescription "Single card display" -CommitDescription "Fix single card display" -Related "YS-205 (blocks)"
#>
param(
    [Parameter(Mandatory)][ValidateSet('feature', 'bugfix', 'hotfix', 'refactor', 'chore', 'docs', 'test')][string]$Type,
    [Parameter(Mandatory)][ValidatePattern('^[A-Z][A-Z0-9]+-\d+$')][string]$Key,
    [Parameter(Mandatory)][string]$BranchDescription,
    [Parameter(Mandatory)][string]$CommitDescription,
    [string]$ParentType,
    [string]$ParentKey,
    [string]$Target,
    [string]$Repo,   # picks the repo's devBranch from ai-project/repos.json as the default target
    [string[]]$Related
)
$ErrorActionPreference = 'Stop'

if (($ParentType -and -not $ParentKey) -or ($ParentKey -and -not $ParentType)) { throw 'Pass both -ParentType and -ParentKey, or neither.' }
if ($ParentType -and $ParentType.Trim() -ieq 'Epic') { throw 'An Epic parent must not appear in branch or commit subject (no Epic in branch/commit rule). Leave -ParentType/-ParentKey out and pass the parent with -Related instead.' }
foreach ($pair in @(
    @{ Name = 'BranchDescription'; Value = $BranchDescription },
    @{ Name = 'CommitDescription'; Value = $CommitDescription },
    @{ Name = 'ParentType'; Value = $ParentType },
    @{ Name = 'Target'; Value = $Target }
)) {
    if ($pair.Value -and ($pair.Value -match '[^\x00-\x7F]')) {
        throw "$($pair.Name) contains non-ASCII characters; branch/commit/PR text must be English only (L-001)."
    }
}
foreach ($relItem in @($Related)) {
    if ($relItem -and ($relItem -match '[^\x00-\x7F]')) {
        throw "Related entry '$relItem' contains non-ASCII characters; commit text must be English only (L-001)."
    }
}
$defaultDev = 'dev'
if ($Repo) {
    $reposFile = Join-Path $PSScriptRoot '../repos.json'
    if (Test-Path -LiteralPath $reposFile) {
        $entry = (Get-Content -Raw -Encoding UTF8 -LiteralPath $reposFile | ConvertFrom-Json).$Repo
        if ($entry -and $entry.devBranch) { $defaultDev = [string]$entry.devBranch }
    }
}
$defaultTarget = if ($Type -eq 'hotfix') { 'hotfix' } else { $defaultDev }
if ($Target -eq $defaultTarget) { $Target = $null }

$words = ($BranchDescription -replace '[^A-Za-z0-9\s-]', '' -split '[\s-]+' | Where-Object { $_ })
if ($words.Count -eq 0) { throw 'Branch description is empty after cleaning.' }
$desc = ($words | ForEach-Object { $_ }) -join '-'
$desc = $desc.Substring(0, 1).ToUpperInvariant() + $desc.Substring(1)

$branch = "$Type/"
if ($Target) { $branch += "$Target-" }
$branch += $Key
if ($ParentType) { $branch += "-$($ParentType -replace '\s+', '-')-$ParentKey" }
$branch += "-$desc"
if ($branch -eq "$Type/$Key") { throw 'A branch named exactly <type>/<KEY> is not allowed.' }

$subject = $Type
if ($Target) { $subject += "($Target)" }
$subject += ": $Key"
if ($ParentType) { $subject += " ($ParentType $ParentKey)" }
$subject += " $($CommitDescription.Trim())"
if ($subject.Length -gt 72) { throw "Commit subject is $($subject.Length) characters (max 72): shorten the description." }

$message = $subject
if ($Related -and $Related.Count -gt 0) { $message += "`n`nRelated: $($Related -join ', ')" }
[pscustomobject]@{
    branch = $branch; commit = $message; prTitle = $subject
    baseBranch = if ($Target) { $Target } else { $defaultTarget }
} | ConvertTo-Json -Compress
