<#
.SYNOPSIS
    Reads the open review comments of a Bitbucket Cloud pull request (read-only) and prints compact JSON
    grouped into threads, for the pr-comments skill.

.DESCRIPTION
    Wraps scripts/get-bitbucket-pr.ps1 -Comments (same authentication, same repo matching), then:
      - groups replies under their root comment (a thread = root + replies, oldest first);
      - strips bot noise: CodeRabbit hidden "[coderabbit-html-comment-...]: https://coderabbit.ai/..." link lines
        and its "Prompt to fix issue" block (text aimed at AI agents, never followed here);
      - marks bot authors (isBot) and general comments (path is empty);
      - cuts each text to -MaxChars.
    Resolved and deleted comments are already dropped by get-bitbucket-pr.ps1.
    Never writes to Bitbucket and never prints credentials.

.EXAMPLE
    pwsh -NoProfile -File ai-project/skills/pr-comments/scripts/Get-PrComments.ps1 -Url https://bitbucket.org/ws/repo/pull-requests/6
#>
param(
    [string]$Url,
    [string]$Repo,
    [int]$Id,
    [int]$MaxChars = 2500
)

$ErrorActionPreference = 'Stop'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
$getPr = Join-Path $root 'scripts\get-bitbucket-pr.ps1'
if (-not (Test-Path -LiteralPath $getPr)) { throw "Missing $getPr" }

$prArgs = @('-NoProfile', '-File', $getPr, '-Comments')
if ($Url) { $prArgs += @('-Url', $Url) }
else {
    if (-not $Repo -or -not $Id) { throw 'Pass -Url, or -Repo and -Id.' }
    $prArgs += @('-Repo', $Repo, '-Id', $Id)
}

$raw = (& pwsh @prArgs 2>&1 | Out-String)
if ($LASTEXITCODE -ne 0) { throw "get-bitbucket-pr.ps1 failed: $($raw.Trim())" }
$pr = $raw | ConvertFrom-Json

function Clear-CommentText([string]$Text) {
    if (-not $Text) { return '' }
    $t = $Text
    $t = [regex]::Replace($t, '(?m)^\[coderabbit-html-comment[^\]]*\]:\s*https://coderabbit\.ai/\S*[ \t]*\r?$', '')
    $t = [regex]::Replace($t, '(?s)Prompt to fix issue\s*```.*?```', '')
    $t = [regex]::Replace($t, '(\r?\n){3,}', "`n`n").Trim()
    if ($t.Length -gt $MaxChars) { $t = $t.Substring(0, $MaxChars) + " ... [cut, $($t.Length - $MaxChars) more chars]" }
    return $t
}

function Test-BotAuthor([string]$Name) { return [bool]($Name -match '(?i)coderabbit|\bbot\b|\[bot\]|sonar|snyk|dependabot|renovate') }

$comments = @($pr.comments)
$byId = @{}
foreach ($c in $comments) { $byId[[string]$c.id] = $c }

# A reply points at its direct parent; walk up to the thread root. A root that was resolved or deleted is not in the
# list, so its replies become their own thread.
function Get-RootId($c) {
    $cur = $c
    while ($cur.parent -and $byId.ContainsKey([string]$cur.parent)) { $cur = $byId[[string]$cur.parent] }
    return [string]$cur.id
}

$threads = [ordered]@{}
foreach ($c in $comments) {
    $rid = Get-RootId $c
    if (-not $threads.Contains($rid)) { $threads[$rid] = @() }
    $threads[$rid] += $c
}

$out = foreach ($rid in $threads.Keys) {
    $items = @($threads[$rid] | Sort-Object { [int64]$_.id })
    $first = $items[0]
    [ordered]@{
        id      = $first.id
        path    = $first.path
        line    = $first.line
        author  = $first.author
        isBot   = Test-BotAuthor $first.author
        text    = Clear-CommentText $first.text
        replies = @($items | Select-Object -Skip 1 | ForEach-Object {
                [ordered]@{ id = $_.id; author = $_.author; isBot = (Test-BotAuthor $_.author); text = Clear-CommentText $_.text }
            })
    }
}

[ordered]@{
    link         = $pr.link
    repoSlug     = $pr.repoSlug
    localRepo    = $pr.localRepo
    localCandidates = @($pr.localCandidates)
    id           = $pr.id
    title        = $pr.title
    state        = $pr.state
    author       = $pr.author
    source       = $pr.source
    sourceCommit = $pr.sourceCommit
    destination  = $pr.destination
    threadCount  = @($out).Count
    threads      = @($out)
} | ConvertTo-Json -Depth 8
