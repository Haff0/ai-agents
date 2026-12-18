<#
.SYNOPSIS
  Read-only poll for the periodic CodeRabbit loop: prints NO_NEW, or the new unresolved CodeRabbit inline threads.
.DESCRIPTION
  Lists the open PRs of ecr-tms-api whose author is the user (author uuid from the state file, set on the first run
  from PR -SeedPr), reads each PR's comments, and keeps only top-level inline comments by coderabbitai that are
  unresolved, not deleted, created after the state file's sinceUtc and not yet in its handled list.
  Output: the single line NO_NEW when there is nothing; otherwise a JSON array (key, pr, source, path, line, text).
  A key stays in the output on every run until it is passed to -Mark (after it was fixed or recorded as a question).
  Never writes to Bitbucket and never prints credentials. Credentials come from BITBUCKET_ACCESS_TOKEN, or
  BITBUCKET_EMAIL + BITBUCKET_API_TOKEN (Process or User scope), like scripts/get-bitbucket-pr.ps1.
  Exit codes: 0 ok, 2 error (one line starting with ERROR:).
.EXAMPLE
  pwsh -NoProfile -File ai-project/skills/pr-comments/scripts/Get-NewCodeRabbitThreads.ps1
  pwsh -NoProfile -File ai-project/skills/pr-comments/scripts/Get-NewCodeRabbitThreads.ps1 -Mark '5:123','6:456'
#>
param(
    [string]$StateFile = (Join-Path $env:USERPROFILE '.claude\coderabbit-loop\state.json'),
    [string[]]$Mark,
    [string]$Workspace = 'ecrsolutions',
    [string]$Slug = 'ecr-tms-api',
    [int]$SeedPr = 5,
    [string]$InitialSinceUtc = '2026-12-17T06:59:18Z',
    [int]$MaxChars = 1800
)

$ErrorActionPreference = 'Stop'

function Get-EnvValue([string]$Name) {
    $value = [Environment]::GetEnvironmentVariable($Name, 'Process')
    if (-not $value) { $value = [Environment]::GetEnvironmentVariable($Name, 'User') }
    return $value
}

function Get-AuthHeader {
    $token = Get-EnvValue 'BITBUCKET_ACCESS_TOKEN'
    $email = Get-EnvValue 'BITBUCKET_EMAIL'
    $apiToken = Get-EnvValue 'BITBUCKET_API_TOKEN'
    if ($token -and $token.StartsWith('ATATT') -and -not $apiToken) { $apiToken = $token; $token = $null }
    if ($token) { return @{ Authorization = "Bearer $token" } }
    if ($email -and $apiToken) {
        $b64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("${email}:${apiToken}"))
        return @{ Authorization = "Basic $b64" }
    }
    throw 'No Bitbucket credentials. Set BITBUCKET_ACCESS_TOKEN (or BITBUCKET_EMAIL + BITBUCKET_API_TOKEN).'
}

function Get-AllPages([string]$Uri, [hashtable]$Headers) {
    $items = @()
    while ($Uri) {
        $page = Invoke-RestMethod -Uri $Uri -Headers $Headers -Method Get -PreserveAuthorizationOnRedirect
        $items += @($page.values)
        $Uri = $page.next
    }
    return $items
}

function Save-State($State) {
    $State | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $StateFile -Encoding UTF8
}

try {
    # --- State ---
    if (Test-Path -LiteralPath $StateFile) {
        $state = Get-Content -LiteralPath $StateFile -Raw -Encoding UTF8 | ConvertFrom-Json
    } else {
        $state = [pscustomobject]@{ sinceUtc = $InitialSinceUtc; authorUuid = ''; handled = @(); lastRunUtc = '' }
    }
    $handled = @($state.handled | Where-Object { $_ })

    if ($Mark) {
        # pwsh -File passes -Mark 'a','b' as the single string "a,b" (quotes may stay literal): split and clean it.
        $Mark = @($Mark | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim().Trim("'", '"').Trim() } | Where-Object { $_ })
        $state.handled = @($handled + $Mark | Select-Object -Unique)
        Save-State $state
        Write-Output "MARKED $($Mark.Count)"
        exit 0
    }

    $headers = Get-AuthHeader
    $api = "https://api.bitbucket.org/2.0/repositories/$Workspace/$Slug"

    # --- Author: the user's PRs only ---
    if (-not $state.authorUuid) {
        $seed = Invoke-RestMethod -Uri "$api/pullrequests/${SeedPr}?fields=author.uuid" -Headers $headers -Method Get -PreserveAuthorizationOnRedirect
        $state.authorUuid = $seed.author.uuid
    }

    $since = ([datetimeoffset]$state.sinceUtc).UtcDateTime
    $prs = Get-AllPages "$api/pullrequests?state=OPEN&pagelen=50&fields=values.id,values.source.branch.name,values.author.uuid,next" $headers |
        Where-Object { $_.author.uuid -eq $state.authorUuid }

    $found = @()
    $fields = 'values.id,values.created_on,values.deleted,values.resolution,values.user.display_name,values.user.nickname,values.inline,values.parent.id,values.content.raw,next'
    foreach ($pr in $prs) {
        $comments = Get-AllPages "$api/pullrequests/$($pr.id)/comments?pagelen=100&fields=$fields" $headers
        foreach ($c in $comments) {
            $who = "$($c.user.display_name) $($c.user.nickname)"
            if ($who -notmatch '(?i)coderabbit') { continue }
            if ($c.deleted -or $c.resolution -or $c.parent -or -not $c.inline) { continue }
            if (([datetimeoffset]$c.created_on).UtcDateTime -le $since) { continue }
            $key = "$($pr.id):$($c.id)"
            if ($handled -contains $key) { continue }
            $text = "$($c.content.raw)"
            if ($text.Length -gt $MaxChars) { $text = $text.Substring(0, $MaxChars) + ' [truncated]' }
            $found += [ordered]@{
                key    = $key
                pr     = $pr.id
                source = $pr.source.branch.name
                path   = $c.inline.path
                line   = if ($c.inline.to) { $c.inline.to } else { $c.inline.from }
                text   = $text
            }
        }
    }

    $state.lastRunUtc = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    Save-State $state

    if ($found.Count -eq 0) { Write-Output 'NO_NEW'; exit 0 }
    ConvertTo-Json -InputObject @($found) -Depth 4
    exit 0
}
catch {
    $msg = ($_.Exception.Message -replace '\s+', ' ')
    Write-Output "ERROR: $msg"
    exit 2
}
