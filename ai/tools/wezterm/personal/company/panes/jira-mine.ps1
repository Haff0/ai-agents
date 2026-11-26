# Open Jira issues (Jira Cloud REST, search/jql): yours, plus the ones assigned to the people listed in jira-team.txt next to this
# script. Needs three USER environment variables (set once, restart WezTerm): JIRA_BASE_URL (e.g. https://yourcompany.atlassian.net),
# JIRA_EMAIL, JIRA_API_TOKEN (create one at https://id.atlassian.com/manage-profile/security/api-tokens). The token is never
# written to a file here.
#
# jira-team.txt: one person per line, "name | role" (roles: BE, FE, BOSS, anything). The name is matched with the words of the
# Jira display name, accents and case ignored ("An" matches "Tran Van An", not "Anh"; "Tran Van An" needs all three
# words). Lines starting with # are comments. Without the file only your own issues are shown.
param([string]$Jql = 'assignee = currentUser() AND statusCategory != Done ORDER BY updated DESC', [int]$Days = 60, [int]$MaxPages = 5)
$base = $env:JIRA_BASE_URL; $mail = $env:JIRA_EMAIL; $tok = $env:JIRA_API_TOKEN
if (-not ($base -and $mail -and $tok)) {
    'Not configured. Set these user environment variables, then restart WezTerm:'
    '  JIRA_BASE_URL    e.g. https://yourcompany.atlassian.net'
    '  JIRA_EMAIL       your Atlassian account email'
    '  JIRA_API_TOKEN   API token from id.atlassian.com > Security > API tokens'
    return
}
$h = @{ Authorization = 'Basic ' + [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes("${mail}:${tok}")); Accept = 'application/json' }
$fields = 'summary,status,priority,updated,assignee'
# A token created WITH scopes only works through the gateway api.atlassian.com/ex/jira/<cloudId>: the site URL answers 200
# with empty data. The cloud ID is public (<site>/_edge/tenant_info) or can be set in JIRA_CLOUD_ID. A token without scopes
# works on the site URL, so that is the fallback.
$cloud = $env:JIRA_CLOUD_ID
if (-not $cloud) { try { $cloud = (Invoke-RestMethod -Uri ($base.TrimEnd('/') + '/_edge/tenant_info') -TimeoutSec 10).cloudId } catch { $cloud = $null } }
$roots = @(); if ($cloud) { $roots += "https://api.atlassian.com/ex/jira/$cloud" }; $roots += $base.TrimEnd('/')
function Search([string]$jql) {
    $all = @(); $next = ''
    for ($p = 0; $p -lt $MaxPages; $p++) {
        $path = '/rest/api/3/search/jql?jql=' + [uri]::EscapeDataString($jql) + "&maxResults=100&fields=$fields$next"
        $res = $null; $err = $null
        foreach ($root in $script:roots) {
            try { $res = Invoke-RestMethod -Uri ($root + $path) -Headers $h -TimeoutSec 20; $script:roots = @($root); break }
            catch { $err = $_.Exception.Message }
        }
        if (-not $res) { throw $err }
        $all += @($res.issues)
        if ($res.isLast -or -not $res.nextPageToken) { break }
        $next = '&nextPageToken=' + [uri]::EscapeDataString($res.nextPageToken)
    }
    return $all
}
function Normalize([string]$s) {
    if (-not $s) { return '' }
    $d = $s.Normalize([Text.NormalizationForm]::FormD)
    $sb = [Text.StringBuilder]::new()
    foreach ($c in $d.ToCharArray()) { if ([Globalization.CharUnicodeInfo]::GetUnicodeCategory($c) -ne 'NonSpacingMark') { [void]$sb.Append($c) } }
    return ($sb.ToString() -replace 'đ', 'd' -replace 'Đ', 'D').ToLowerInvariant().Trim()
}
function Words([string]$s) { @((Normalize $s) -split '[^a-z0-9]+' | Where-Object { $_ }) }

$mine = @(); $team = @(); $roster = @()
try {
    $mine = @(Search $Jql)
    $teamFile = Join-Path $PSScriptRoot 'jira-team.txt'
    if (Test-Path -LiteralPath $teamFile) {
        foreach ($l in [IO.File]::ReadAllLines($teamFile, [Text.Encoding]::UTF8)) {
            if ($l -match '^\s*(#|$)') { continue }
            $name, $role = ($l -split '\|', 2) | ForEach-Object { $_.Trim() }
            if ($name) { $roster += [pscustomobject]@{ Name = $name; Words = @(Words $name); Role = $(if ($role) { $role.ToUpper() } else { 'TEAM' }); Hits = 0 } }
        }
        if ($roster) { $team = @(Search "assignee is not EMPTY AND statusCategory != Done AND updated >= -${Days}d ORDER BY updated DESC") }
    }
}
catch { 'Jira request failed: ' + $_.Exception.Message; return }

$rows = @()
$mineKeys = @{}
foreach ($i in $mine) { $mineKeys[$i.key] = 1; $rows += [pscustomobject]@{ Issue = $i; Role = 'ME' } }
foreach ($i in $team) {
    if ($mineKeys.ContainsKey($i.key)) { continue }
    $w = @(Words ([string]$i.fields.assignee.displayName))
    $hit = $roster | Where-Object { $r = $_; $r.Words.Count -gt 0 -and @($r.Words | Where-Object { $w -notcontains $_ }).Count -eq 0 } | Select-Object -First 1
    if ($hit) { $hit.Hits++; $rows += [pscustomobject]@{ Issue = $i; Role = $hit.Role } }
}
if (-not $rows) { 'Nothing assigned to you that is not Done.'; return }

$roleRank = @{ ME = 0; BOSS = 1; BE = 2; FE = 3 }
function RoleRank([string]$r) { if ($roleRank.ContainsKey($r)) { return $roleRank[$r] } else { return 9 } }
'OPEN TASKS: ' + (($rows | Group-Object Role | Sort-Object @{ Expression = { RoleRank $_.Name } } | ForEach-Object { '{0} {1}' -f $_.Name, $_.Count }) -join ', ') + $(if ($roster) { "   (team: updated in the last $Days days)" } else { '' })
$none = @($roster | Where-Object { $_.Hits -eq 0 } | ForEach-Object { $_.Name })
if ($none) { 'No open task in the last {0} days for: {1} (check the name in jira-team.txt)' -f $Days, ($none -join ', ') }
$fmt = '  {0,-11} {1,-19} {2,-7} {3,-8} {4,-8} {5}'
$fmt -f 'KEY', 'ASSIGNEE', 'ROLE', 'PRIORITY', 'UPDATED', 'SUMMARY'
# Grouped by status, in working order: what is being done first, then review, then deploy, then not started. A status that is
# not in this list goes after the known ones, alphabetically.
$order = 'In Progress', 'Code Review', 'In Review', 'Review', 'Testing', 'QA', 'UAT', 'Deploying', 'Ready for Deploy', 'Blocked', 'On Hold', 'To Do', 'Open', 'Backlog'
function Rank([string]$name) {
    for ($k = 0; $k -lt $order.Count; $k++) { if ($order[$k] -ieq $name) { return $k } }
    return 100
}
function Updated($row) { [datetimeoffset]::Parse($row.Issue.fields.updated, [Globalization.CultureInfo]::InvariantCulture) }
$groups = $rows | Group-Object { [string]$_.Issue.fields.status.name } | Sort-Object @{ Expression = { Rank $_.Name } }, Name
foreach ($g in $groups) {
    '{0} ({1})' -f $g.Name.ToUpper(), $g.Count
    foreach ($x in ($g.Group | Sort-Object @{ Expression = { RoleRank $_.Role } }, @{ Expression = { Updated $_ }; Descending = $true })) {
        $f = $x.Issue.fields
        $s = ((Get-Date) - (Updated $x).LocalDateTime)
        $age = if ($s.TotalHours -lt 48) { '{0}h ago' -f [int]$s.TotalHours } else { '{0}d ago' -f [int]$s.TotalDays }
        $who = [string]$f.assignee.displayName; if ($who.Length -gt 18) { $who = $who.Substring(0, 17) + '>' }
        $fmt -f $x.Issue.key, $who, ([string][char]0x25CF + ' ' + $x.Role), [string]$f.priority.name, $age, $f.summary
    }
}
