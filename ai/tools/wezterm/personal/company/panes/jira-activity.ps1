# Which Jira tasks were worked on lately, from the task logs documentation/jira-tasks/jt-<Repo>/<KEY>/log.md of the company
# workspace. The date is the latest "### yyyy-MM-dd ..." entry heading in each log (file times are useless: checkouts touch them).
param([string]$Root = (Join-Path $HOME 'source/repos/Claude'))
$dir = Join-Path $Root 'documentation/jira-tasks'
$rows = foreach ($f in Get-ChildItem -LiteralPath $dir -Recurse -Filter log.md -File -ErrorAction SilentlyContinue) {
    if ($f.FullName -match '[\\/]_(template|cleanup)') { continue }
    $last = $null; $title = ''
    foreach ($l in [IO.File]::ReadLines($f.FullName)) {
        # Entries look like: ## [2026-11-17 07:48] Bước 2 — Research code   (the time is optional)
        if ($l -match '^##\s+\[(\d{4}-\d{2}-\d{2})(?:\s+(\d{2}:\d{2}))?\]\s*(.*)$') {
            $last = [datetime]::ParseExact($Matches[1] + ' ' + $(if ($Matches[2]) { $Matches[2] } else { '00:00' }), 'yyyy-MM-dd HH:mm', $null)
            $title = $Matches[3]
        }
    }
    if ($last) {
        $repo = ($f.Directory.Parent.Name -replace '^jt-', '')
        [pscustomobject]@{ Date = $last; Repo = $repo; Key = $f.Directory.Name.ToUpper(); Title = $title }
    }
}
$rows = @($rows | Sort-Object Date -Descending | Select-Object -First 20)
if (-not $rows) { 'No dated Jira task log entries yet.'; return }
$today = (Get-Date).Date
foreach ($r in $rows) {
    $days = ($today - $r.Date.Date).Days
    $label = if ($days -le 0) { 'today' } elseif ($days -le 7) { 'this week' } else { 'older' }
    '{0,-10} {1:MM-dd HH:mm}  {2,-11} {3,-10} {4}' -f $label, $r.Date, $r.Repo, $r.Key, $r.Title
}
