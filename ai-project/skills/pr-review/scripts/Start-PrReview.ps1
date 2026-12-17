<#
.SYNOPSIS
    Starts a PR review in one call, like Start-JiraTask.ps1 for a Jira task: reads the PR, fetches its branches
    through the git gateway and creates (or reuses) the review log. Prints one JSON object for the pr-review skill.

.DESCRIPTION
    1. Reads the PR with scripts/get-bitbucket-pr.ps1 (same authentication and repo matching, never prints credentials).
    2. Fetches origin/<source> and origin/<destination> in src/<Repo> through ai/tools/git/Invoke-Git.ps1 (no checkout),
       and reports whether origin/<source> is at the PR's source commit (skip with -NoFetch).
    3. Creates <pr-reviews-dir>/pr-<Repo>/<id>/log.md and its README row with ai/tools/New-TaskLog.ps1 -Source review,
       filling "Thông tin task" with branches, commit, author and the Jira key found in the branch or title.
       A log that already exists is left as is (a re-review appends to it).
    Writes only the docs log; never writes to Bitbucket. Finish with ai/tools/Finish-Task.ps1 -Source review.

.EXAMPLE
    pwsh -NoProfile -File ai-project/skills/pr-review/scripts/Start-PrReview.ps1 -Url https://bitbucket.org/ws/repo/pull-requests/812
#>
param(
    [string]$Url,
    [string]$Repo,
    [int]$Id,
    [switch]$NoFetch
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
. (Join-Path $root 'ai\tools\lib\Common.ps1')

# --- 1. Read the PR --------------------------------------------------------------
$prArgs = @('-NoProfile', '-File', (Join-Path $root 'scripts\get-bitbucket-pr.ps1'))
if ($Url) { $prArgs += @('-Url', $Url) }
elseif ($Repo -and $Id) { $prArgs += @('-Repo', $Repo, '-Id', $Id) }
else { throw 'Pass -Url, or -Repo and -Id.' }
$raw = (& pwsh @prArgs 2>&1 | Out-String)
if ($LASTEXITCODE -ne 0) { throw "get-bitbucket-pr.ps1 failed: $($raw.Trim())" }
$pr = $raw | ConvertFrom-Json

$localRepo = if ($pr.localRepo) { $pr.localRepo } elseif ($Repo -and @($pr.localCandidates) -contains $Repo) { $Repo } else { $null }
if (-not $localRepo) {
    [ordered]@{ ok = $false; error = 'Cannot tell which local repo this PR belongs to; rerun with -Repo.'; candidates = @($pr.localCandidates) } |
        ConvertTo-Json -Compress
    exit 1
}
$jiraKey = if ("$($pr.source) $($pr.title)" -match '\b([A-Z][A-Z0-9]+-\d+)\b') { $Matches[1] } else { $null }
$range = "origin/$($pr.destination)...origin/$($pr.source)"

# --- 2. Fetch through the gateway ------------------------------------------------
$fetch = [ordered]@{ done = $false; sourceAtPrCommit = $null; detail = $null }
if (-not $NoFetch -and $pr.state -ne 'MERGED') {
    $invokeGit = Join-Path $root 'ai\tools\git\Invoke-Git.ps1'
    $repoDir = Join-Path $root "src\$localRepo"
    $out = (& pwsh -NoProfile -File $invokeGit -C $repoDir fetch origin $pr.source $pr.destination 2>&1 | Out-String)
    if ($LASTEXITCODE -eq 0) {
        $fetch.done = $true
        $head = (& pwsh -NoProfile -File $invokeGit -C $repoDir rev-parse "origin/$($pr.source)" 2>&1 | Out-String).Trim()
        $fetch.sourceAtPrCommit = $head.StartsWith([string]$pr.sourceCommit)
    } else { $fetch.detail = $out.Trim() }
}

# --- 3. Review log ---------------------------------------------------------------
$title = "$localRepo #$($pr.id) $($pr.title)"
$newLog = & (Join-Path $root 'ai\tools\New-TaskLog.ps1') -Source review -Id $pr.id -Repo $localRepo -Title $title `
    -Request "Review code change của PR $($pr.link)" -SourceLink "[$localRepo #$($pr.id)]($($pr.link))" | ConvertFrom-Json

if ($newLog.created) {
    $text = Read-TextFile $newLog.log
    $text = $text -replace '(?m)^- Phụ thuộc/liên quan: .*$', "- Phụ thuộc/liên quan: Jira $(if ($jiraKey) { $jiraKey } else { 'không thấy key trong branch/title' })."
    $text = $text -replace '(?m)^- Checkout: .*$', ("- Checkout: không checkout; diff ``$range`` trong ``src/$localRepo``, source commit ``$($pr.sourceCommit)``.`n" +
        "- PR: ``$($pr.source)`` -> ``$($pr.destination)``, tác giả $($pr.author), trạng thái $($pr.state), $($pr.filesChanged) file.")
    Write-TextFile -Path $newLog.log -Text $text
}

[ordered]@{
    ok           = $true
    log          = $newLog.log
    logCreated   = [bool]$newLog.created
    id           = "$localRepo-PR-$($pr.id)"
    localRepo    = $localRepo
    jiraKey      = $jiraKey
    title        = $pr.title
    state        = $pr.state
    author       = $pr.author
    link         = $pr.link
    source       = $pr.source
    destination  = $pr.destination
    sourceCommit = $pr.sourceCommit
    diffRange    = $range
    fetch        = $fetch
    filesChanged = $pr.filesChanged
    diffstat     = $pr.diffstat
} | ConvertTo-Json -Depth 5
