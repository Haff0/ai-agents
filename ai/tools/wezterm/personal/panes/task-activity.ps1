# Which plans were worked on lately. The date is the latest "### yyyy-MM-dd ..." entry heading in each task log
# (file times are useless: git checkouts and moves touch every log).
param([string]$Repo)
$root = Join-Path $Repo 'documentation/plan-tasks'
$rows = foreach ($f in Get-ChildItem -LiteralPath $root -Recurse -Filter log.md -File -ErrorAction SilentlyContinue) {
    $last = $null; $title = ''
    foreach ($l in [IO.File]::ReadLines($f.FullName)) {
        if ($l -match '^###\s+(\d{4}-\d{2}-\d{2})\s*(?:[^\w\s]\s*)?(.*)$') { $last = [datetime]$Matches[1]; $title = $Matches[2] }
    }
    if ($last) { [pscustomobject]@{ Date = $last; Name = $f.Directory.Name; Title = $title } }
}
$rows = @($rows | Sort-Object Date -Descending | Select-Object -First 16)
if (-not $rows) { 'No dated task log entries yet.'; return }
$today = (Get-Date).Date
foreach ($r in $rows) {
    $days = ($today - $r.Date).Days
    $label = if ($days -le 0) { 'today' } elseif ($days -le 7) { 'this week' } else { 'older' }
    '{0,-10} {1:MM-dd}  {2,-44} {3}' -f $label, $r.Date, $r.Name, $r.Title
}
