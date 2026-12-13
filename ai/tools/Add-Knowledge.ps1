<#
.SYNOPSIS
  Queues one piece of learned knowledge in the inbox of the right tier (plan 084). No approval needed.
.DESCRIPTION
  -Tier general  -> <knowledgeDir>/inbox.md           (reusable in any project)
  -Tier project  -> <docsDir>/<repo>/knowledge/inbox.md (repo name lower-case; 'overview' for cross-repo facts)
  Block format:
    ## KI-YYYYMMDD-NNN / - Tier: ...; Repo: ...; Topic: ... / - Fact / - When / - Evidence / - Source
  Refuses secrets and e-mail addresses. For the general tier it also refuses the project name, repo names,
  '<reposDir>/' paths and the 'forbidden' strings of ai/kit.json, so project facts cannot leak into the
  general tier. The daily routine daily-knowledge-distill turns inbox entries into cards.
.EXAMPLE
  pwsh -NoProfile -File ai/tools/Add-Knowledge.ps1 -Tier general -Topic ef-core -Fact "..." -When "..." -Evidence "..." -Source "thread"
#>
param(
    [Parameter(Mandatory)][ValidateSet('general', 'project')][string]$Tier,
    [string]$Repo,
    [Parameter(Mandatory)][string]$Topic,
    [Parameter(Mandatory)][string]$Fact,
    [Parameter(Mandatory)][string]$When,
    [Parameter(Mandatory)][string]$Evidence,
    [string]$Source = 'thread',
    [string]$Root
)
. (Join-Path $PSScriptRoot 'lib/Common.ps1')

$Root = Get-RepoRoot $Root
$cfg = Get-ProjectConfig $Root

foreach ($v in @($Topic, $Fact, $When, $Evidence, $Source, $Repo)) {
    if ($v -match '[\r\n]') { throw 'Each field must be a single line.' }
}
if ($Topic -notmatch '^[a-z0-9]+(-[a-z0-9]+)*$') { throw "Topic must be kebab-case (for example ef-core), got '$Topic'." }

$all = "$Topic $Fact $When $Evidence $Source"
if ($all -match '(?i)(password|passwd|secret|token|api[_-]?key|bearer|connectionstring)\s*[:=]\s*\S{6,}' -or
    $all -match '(sk-[A-Za-z0-9]{16,}|ghp_[A-Za-z0-9]{20,}|AKIA[0-9A-Z]{16}|eyJ[A-Za-z0-9_-]{20,}\.)') {
    throw 'Text looks like it contains a credential; knowledge must not hold secrets. Remove it and retry.'
}
if ($all -match '[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}') { throw 'Text contains an e-mail address; remove personal data and retry.' }

$repos = @($cfg.repos)
if ($Tier -eq 'general') {
    $kit = Get-Content -Raw -LiteralPath (Join-Path $Root 'ai/kit.json') | ConvertFrom-Json
    $banned = @($kit.forbidden) + $repos + @($cfg.project, "$($cfg.paths.reposDir)/", "$($cfg.paths.reposDir)\")
    $hits = @($banned | Where-Object { $_ -and $all -match "(?i)(?<![A-Za-z0-9])$([regex]::Escape($_))" })
    if ($hits.Count -gt 0) {
        throw "General knowledge must not name this project ($($hits -join ', ')). Neutralize the wording, or use -Tier project -Repo <repo>."
    }
    $dir = Join-Path $Root $cfg.paths.knowledgeDir
    $label = '-'
} else {
    if (-not $Repo) { throw "-Repo is required for -Tier project (one of: $($repos -join ', '), overview)." }
    $match = @($repos + 'overview' | Where-Object { $_ -ieq $Repo })
    if ($match.Count -eq 0) { throw "Unknown repo '$Repo' (one of: $($repos -join ', '), overview)." }
    $label = $match[0]
    $dir = Join-Path $Root "$($cfg.paths.docsDir)/$($label.ToLowerInvariant())/knowledge"
}

if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
$file = Join-Path $dir 'inbox.md'
if (-not (Test-Path -LiteralPath $file)) {
    Write-TextFile -Path $file -Text ("# Knowledge inbox`n`nHàng đợi do ``ai/tools/Add-Knowledge.ps1`` ghi; routine ``daily-knowledge-distill`` xử lý rồi xóa mục đã xong (lịch sử nằm trong git). Không sửa tay.`n")
}

$text = Read-TextFile $file
$nl = Get-Newline $text
$date = (Get-Date).ToString('yyyyMMdd')
$nums = @([regex]::Matches($text, "(?m)^## KI-$date-(\d{3})") | ForEach-Object { [int]$_.Groups[1].Value })
$next = if ($nums.Count -gt 0) { ($nums | Measure-Object -Maximum).Maximum + 1 } else { 1 }
$id = 'KI-{0}-{1:000}' -f $date, $next

$block = @("## $id", "- Tier: $Tier; Repo: $label; Topic: $Topic", "- Fact: $Fact", "- When: $When", "- Evidence: $Evidence", "- Source: $Source")
Write-TextFile -Path $file -Text ($text.TrimEnd() + $nl + $nl + ($block -join $nl) + $nl)
[pscustomobject]@{ id = $id; tier = $Tier; repo = $label; file = $file } | ConvertTo-Json -Compress
