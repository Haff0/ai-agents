# Plan progress board. Plans live in documentation/plans/<group>/NNN-name/NNN-name.md (groups = progress folders such as
# done-verified, done-unverified, not-done); plans directly under plans/ are accepted too (group "ungrouped"), so the
# board keeps working if the folder layout changes. The status is the first "Trang thai" line of the plan file.
param([string]$Repo)
$root = Join-Path $Repo 'documentation/plans'
function Read-Plan($dir, [string]$group) {
    $md = Join-Path $dir.FullName ($dir.Name + '.md')
    $status = ''; $detail = ''
    if (Test-Path -LiteralPath $md) {
        foreach ($l in [IO.File]::ReadLines($md)) {
            if ($l -match '^- \*\*Tr\S+ th\S+:\*\*\s*(.+)$') {
                $t = $Matches[1]
                if ($t -match '^([A-Za-z-]+)\s*(?:[^\w\s]\s*)?(.*)$') { $status = $Matches[1].ToLower(); $detail = $Matches[2] } else { $detail = $t }
                break
            }
        }
    }
    $detail = $detail -replace '[`*]', ''
    if ($detail -notmatch '\(') { $detail = $detail.TrimEnd(')') }
    [pscustomobject]@{ Group = $group; Name = $dir.Name; Status = $status; Detail = $detail }
}
$plans = foreach ($d in Get-ChildItem -LiteralPath $root -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -notin 'diagram', 'overviews' }) {
    if ($d.Name -match '^\d{3}-') { Read-Plan $d 'ungrouped' }
    else { foreach ($pd in Get-ChildItem -LiteralPath $d.FullName -Directory -ErrorAction SilentlyContinue) { Read-Plan $pd $d.Name } }
}
$plans = @($plans)
if (-not $plans) { 'No plans found under documentation/plans.'; return }
$groups = ($plans | Group-Object Group | ForEach-Object { '{0} {1}' -f $_.Name, $_.Count }) -join ' | '
'PLANS  {0} total | {1}' -f $plans.Count, $groups
''
$open = @($plans | Where-Object { $_.Group -eq 'not-done' -or ($_.Group -eq 'ungrouped' -and $_.Status -in 'in-progress', 'approved', 'draft') })
$unverified = @($plans | Where-Object { $_.Group -eq 'done-unverified' })
$cnt = ($open | Group-Object Status | Sort-Object Name | ForEach-Object { '{0} {1}' -f $_.Name, $_.Count }) -join ' | '
'OPEN PLANS  {0} ({1})   list: plan pipeline pane' -f $open.Count, $cnt
''
'DONE, NOT VERIFIED (real-run acceptance pending)'
foreach ($p in $unverified) { '{0,-34} {1}' -f $p.Name, $p.Detail }
