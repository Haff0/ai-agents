# Documentation health for the BA: plans without a customer overview, and open TODO/TBD items in recent docs.
param([string]$Repo)
$docs = [IO.Path]::GetFullPath((Join-Path $Repo 'documentation'))
# Older plans are not backfilled by policy, so only plans that are still open (not-done) are flagged.
$all = 0; $withOverview = 0; $missing = @()
$planDirs = foreach ($d in Get-ChildItem -LiteralPath (Join-Path $docs 'plans') -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -notin 'diagram', 'overviews' }) {
    if ($d.Name -match '^\d{3}-') { [pscustomobject]@{ Dir = $d; Open = $true } }
    else { foreach ($pd in Get-ChildItem -LiteralPath $d.FullName -Directory -ErrorAction SilentlyContinue) { [pscustomobject]@{ Dir = $pd; Open = ($d.Name -eq 'not-done') } } }
}
foreach ($x in $planDirs) {
    $all++
    if (Test-Path -LiteralPath (Join-Path $x.Dir.FullName 'overview.md')) { $withOverview++ }
    elseif ($x.Open) { $missing += $x.Dir.Name }
}'Customer overviews: {0} of {1} plans have one' -f $withOverview, $all
if ($missing) {
    'Open plans without overview.md: {0}' -f $missing.Count
    $missing | Select-Object -First 8 | ForEach-Object { '  - ' + $_ }
    if ($missing.Count -gt 8) { '  ... +{0} more' -f ($missing.Count - 8) }
}
else { 'All open plans have an overview.md.' }
''
$cut = (Get-Date).AddDays(-7)
$recent = Get-ChildItem -LiteralPath $docs -Recurse -Filter *.md -File -ErrorAction SilentlyContinue |
    Where-Object { $_.LastWriteTime -gt $cut -and $_.FullName -notmatch '[\\/]plan-tasks[\\/]' }
$hits = @($recent | Select-String -Pattern '\b(TODO|TBD|FIXME)\b|\?\?\?' -ErrorAction SilentlyContinue | Select-Object -First 12)
if (-not $hits) { 'No TODO / TBD / FIXME in docs changed this week.'; return }
'Open items in docs changed this week (first {0}):' -f $hits.Count
foreach ($h in $hits) {
    $text = $h.Line.Trim(); if ($text.Length -gt 90) { $text = $text.Substring(0, 90) + '...' }
    '{0}:{1} {2}' -f $h.Path.Substring($docs.Length + 1), $h.LineNumber, $text
}


