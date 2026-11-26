# Open pull requests on Bitbucket Cloud (workspace ecrsolutions) for the repos behind Membership and Stock / Ticketing.
# Auth: BB_EMAIL + BB_TOKEN (Basic) or BITBUCKET_ACCESS_TOKEN (Bearer), read from the User environment. Never printed.
# The token has no read:user scope, so "mine" is matched by author name against git config user.name (accents ignored),
# or against the BB_ME_NAME environment variable when it is set.
#
# The list is grouped by author by default (one block per person, you first); key 5 switches to a flat list.
# Column filters: WezTerm (Ctrl+Alt+F, then 1..5 / 0) writes one digit into state/bb-cmd.txt and asks the pane to refresh.
# This script consumes the command: digit N moves the filter of column N (1 REPO, 2 WHO, 3 AUTHOR, 4 STATUS) to the next value
# that exists in the open PRs, and after the last value back to "all"; 0 clears every filter. Filters of different columns
# combine (AND). The current filters are kept in state/bb-filter.txt (lines "column=value") so they survive refreshes.
param([string]$Workspace = 'ecrsolutions')
$repos = @(
    @{ Label = 'Membership'; Slug = 'ecr-your-membership-api' },
    @{ Label = 'Stock/Tick.'; Slug = 'ecr-your-stock' }
)
$headers = $null
if ($env:BB_EMAIL -and $env:BB_TOKEN) {
    $headers = @{ Authorization = 'Basic ' + [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes("$($env:BB_EMAIL):$($env:BB_TOKEN)")) }
}
elseif ($env:BITBUCKET_ACCESS_TOKEN) { $headers = @{ Authorization = "Bearer $($env:BITBUCKET_ACCESS_TOKEN)" } }
if (-not $headers) {
    'Not configured. Set these user environment variables, then restart WezTerm:'
    '  BB_EMAIL, BB_TOKEN   (or BITBUCKET_ACCESS_TOKEN)'
    return
}
function Normalize([string]$s) {
    if (-not $s) { return '' }
    $d = $s.Normalize([Text.NormalizationForm]::FormD)
    $sb = [Text.StringBuilder]::new()
    foreach ($c in $d.ToCharArray()) { if ([Globalization.CharUnicodeInfo]::GetUnicodeCategory($c) -ne 'NonSpacingMark') { [void]$sb.Append($c) } }
    # Vietnamese d-with-stroke is not decomposed by FormD.
    return ($sb.ToString() -replace 'đ', 'd' -replace 'Đ', 'D').ToLowerInvariant().Trim()
}
$me = if ($env:BB_ME_NAME) { Normalize $env:BB_ME_NAME } else { Normalize (git config user.name 2>$null) }
function Age([string]$iso) {
    $t = ([datetimeoffset]::Parse($iso, [Globalization.CultureInfo]::InvariantCulture)).LocalDateTime
    $s = ((Get-Date) - $t)
    if ($s.TotalMinutes -lt 60) { return '{0}m ago' -f [int]$s.TotalMinutes }
    if ($s.TotalHours -lt 48) { return '{0}h ago' -f [int]$s.TotalHours }
    return '{0}d ago' -f [int]$s.TotalDays
}
# Review status of a PR: draft, changes (a reviewer asked for changes), approved, in review (has reviewers, nobody approved yet),
# no reviewer.
$statusOrder = @('in review', 'changes', 'approved', 'draft', 'no reviewer')
$fields = 'values.id,values.title,values.draft,values.comment_count,values.updated_on,values.author.display_name,values.destination.branch.name,values.reviewers.display_name,values.participants.approved,values.participants.state,values.participants.role,size'
$rows = @(); $errors = @()
$counts = [ordered]@{}
foreach ($r in $repos) {
    $uri = "https://api.bitbucket.org/2.0/repositories/$Workspace/$($r.Slug)/pullrequests?state=OPEN&sort=-updated_on&pagelen=30&fields=$fields"
    try {
        $res = Invoke-RestMethod -Uri $uri -Headers $headers -TimeoutSec 15
        $counts[$r.Label] = [int]$res.size
        foreach ($v in @($res.values)) {
            $author = [string]$v.author.display_name
            $isMine = $me -and ((Normalize $author) -eq $me)
            $reviewMe = $me -and (@($v.reviewers | Where-Object { (Normalize $_.display_name) -eq $me }).Count -gt 0)
            # Old PRs (drafts left open for months) are not review work: they stay in the list but are not flagged.
            $recent = ((Get-Date) - ([datetimeoffset]::Parse($v.updated_on, [Globalization.CultureInfo]::InvariantCulture)).LocalDateTime).TotalDays -le 60
            $who = if ($isMine) { 'mine' } elseif ($reviewMe -and $recent) { 'review me' } else { '' }
            $approved = @($v.participants | Where-Object { $_.approved }).Count
            $changes = @($v.participants | Where-Object { $_.state -eq 'changes_requested' }).Count
            $status = if ($v.draft) { 'draft' }
                      elseif ($changes -gt 0) { 'changes' }
                      elseif ($approved -gt 0) { 'approved' }
                      elseif (@($v.reviewers).Count -gt 0) { 'in review' }
                      else { 'no reviewer' }
            $title = ([string]$v.title) -replace '\s+', ' '
            if ($v.draft) { $title = '[draft] ' + $title }
            $rows += [pscustomobject]@{ Id = $v.id; Repo = $r.Label; Who = $who; Author = $author; Status = $status; Dest = [string]$v.destination.branch.name; Cmt = [int]$v.comment_count; Appr = $approved; Updated = [datetime]$v.updated_on; Age = Age $v.updated_on; Title = $title }
        }
    }
    catch { $errors += ('{0}: {1}' -f $r.Label, $_.Exception.Message) }
}
'OPEN PULL REQUESTS: ' + (($counts.GetEnumerator() | ForEach-Object { '{0} {1}' -f $_.Key, $_.Value }) -join ', ')

# ---- column filters -------------------------------------------------------------------------------------------------------
$stateDir = Join-Path $PSScriptRoot 'state'
[void](New-Item -ItemType Directory -Force -Path $stateDir)
$filterFile = Join-Path $stateDir 'bb-filter.txt'
$cmdFile = Join-Path $stateDir 'bb-cmd.txt'
$columns = @('repo', 'who', 'author', 'status')   # key 1..4
$prop = @{ repo = 'Repo'; who = 'Who'; author = 'Author'; status = 'Status' }
$filter = @{}
$flat = $false   # default: grouped by author; key 5 switches to one flat list (line "group=flat" in the filter file)
if (Test-Path -LiteralPath $filterFile) {
    foreach ($l in [IO.File]::ReadAllLines($filterFile, [Text.Encoding]::UTF8)) {
        $k, $val = $l -split '=', 2
        if ($columns -contains $k -and $val) { $filter[$k] = $val }
        elseif ($k -eq 'group' -and $val -eq 'flat') { $flat = $true }
    }
}
function Values([string]$col) {
    switch ($col) {
        'repo' { @($repos | ForEach-Object { $_.Label } | Where-Object { $l = $_; @($rows | Where-Object { $_.Repo -eq $l }).Count -gt 0 }) }
        'who' { @('mine', 'review me' | Where-Object { $w = $_; @($rows | Where-Object { $_.Who -eq $w }).Count -gt 0 }) }
        'author' { @($rows | Group-Object Author | Sort-Object @{ Expression = 'Count'; Descending = $true }, Name | ForEach-Object { $_.Name }) }
        'status' { @($statusOrder | Where-Object { $s = $_; @($rows | Where-Object { $_.Status -eq $s }).Count -gt 0 }) }
    }
}
if (Test-Path -LiteralPath $cmdFile) {
    $cmd = ([IO.File]::ReadAllText($cmdFile)).Trim()
    Remove-Item -LiteralPath $cmdFile -Force -ErrorAction SilentlyContinue
    if ($cmd -eq '0') { $filter = @{} }
    elseif ($cmd -eq '5') { $flat = -not $flat }
    elseif ($cmd -match '^[1-4]$') {
        $col = $columns[[int]$cmd - 1]
        $vals = @(Values $col)
        $idx = if ($filter[$col]) { [array]::IndexOf($vals, $filter[$col]) } else { -1 }
        if ($filter[$col] -and $idx -ge 0) {
            if ($idx + 1 -ge $vals.Count) { $filter.Remove($col) } else { $filter[$col] = $vals[$idx + 1] }
        }
        elseif ($vals.Count -gt 0) { $filter[$col] = $vals[0] }
        else { $filter.Remove($col) }
    }
    $lines = @($filter.GetEnumerator() | ForEach-Object { '{0}={1}' -f $_.Key, $_.Value })
    if ($flat) { $lines += 'group=flat' }
    try { [IO.File]::WriteAllLines($filterFile, [string[]]$lines, [Text.UTF8Encoding]::new($false)) } catch { }
}
$total = @($rows).Count
foreach ($col in $columns) {
    if ($filter[$col]) { $v = $filter[$col]; $p = $prop[$col]; $rows = @($rows | Where-Object { $_.$p -eq $v }) }
}
$label = if ($filter.Count) { (($columns | Where-Object { $filter[$_] } | ForEach-Object { '{0}={1}' -f $_.ToUpper(), $filter[$_] }) -join '  ') } else { 'none' }
'FILTER: {0}   showing {1} of {2}   view: {3}   [Ctrl+Alt+F then 1 REPO, 2 WHO, 3 AUTHOR, 4 STATUS, 5 group on/off, 0 clear]' -f $label, @($rows).Count, $total, $(if ($flat) { 'flat list' } else { 'grouped by author' })

# ---- table ----------------------------------------------------------------------------------------------------------------
function Bullet($s) { [string][char]0x25CF + ' ' + $s }
if ($rows -and $flat) {
    $fmt = '{0,-6} {1,-12} {2,-10} {3,-18} {4,-14} {5,-9} {6,-4} {7,-4} {8}'
    $fmt -f 'PR', 'REPO [1]', 'WHO [2]', 'AUTHOR [3]', 'STATUS [4]', 'UPDATED', 'CMT', 'OK', 'TITLE (to branch)'
    foreach ($x in ($rows | Sort-Object @{ Expression = { if ($_.Who) { 0 } else { 1 } } }, @{ Expression = 'Updated'; Descending = $true })) {
        $au = if ($x.Author.Length -gt 17) { $x.Author.Substring(0, 16) + '>' } else { $x.Author }
        $fmt -f ('#' + $x.Id), $x.Repo, $x.Who, $au, (Bullet $x.Status), $x.Age, $x.Cmt, $x.Appr, ($x.Title + '  -> ' + $x.Dest)
    }
}
elseif ($rows) {
    # One block per author: yours first, then the others by their most recent PR. Inside a block the newest PR is first.
    $fmt = '  {0,-6} {1,-12} {2,-10} {3,-14} {4,-9} {5,-4} {6,-4} {7}'
    $fmt -f 'PR', 'REPO [1]', 'WHO [2]', 'STATUS [4]', 'UPDATED', 'CMT', 'OK', 'TITLE (to branch)'
    $groups = $rows | Group-Object Author | Sort-Object @{ Expression = { if ((Normalize $_.Name) -eq $me) { 0 } else { 1 } } }, @{ Expression = { ($_.Group | Measure-Object Updated -Maximum).Maximum }; Descending = $true }
    foreach ($g in $groups) {
        '{0}{1} ({2})' -f $g.Name, $(if ((Normalize $g.Name) -eq $me) { ' [you]' } else { '' }), $g.Count
        foreach ($x in ($g.Group | Sort-Object @{ Expression = { if ($_.Who -eq 'review me') { 0 } else { 1 } } }, @{ Expression = 'Updated'; Descending = $true })) {
            $fmt -f ('#' + $x.Id), $x.Repo, $x.Who, (Bullet $x.Status), $x.Age, $x.Cmt, $x.Appr, ($x.Title + '  -> ' + $x.Dest)
        }
    }
}
foreach ($e in $errors) { 'failed ' + $e }
