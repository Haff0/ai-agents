# One row per open plan: status, whether a plan/NNN-* branch exists, its open PR and checks, and whether the plans it
# depends on ("Phu thuoc" line) are all done. "ready" = every dependency is in done-verified or done-unverified.
param([string]$Repo)
Set-Location $Repo
$root = Join-Path $Repo 'documentation/plans'
$plans = foreach ($gd in Get-ChildItem -LiteralPath $root -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -notin 'diagram', 'overviews' }) {
    foreach ($d in Get-ChildItem -LiteralPath $gd.FullName -Directory -ErrorAction SilentlyContinue) {
        $status = ''; $deps = @()
        $md = Join-Path $d.FullName ($d.Name + '.md')
        if (Test-Path -LiteralPath $md) {
            foreach ($l in [IO.File]::ReadLines($md)) {
                if ($l -match '^- \*\*Tr\S+ th\S+:\*\*\s*([A-Za-z-]+)') { $status = $Matches[1].ToLower() }
                elseif ($l -match '^- \*\*Ph\S+ thu\S+:\*\*\s*(.+)$') {
                    $seg = ($Matches[1] -split 'Li\S+ quan')[0]
                    $deps = @([regex]::Matches($seg, '\b\d{3}\b') | ForEach-Object { $_.Value } | Select-Object -Unique)
                }
                elseif ($l -match '^## ') { break }
            }
        }
        [pscustomobject]@{ Group = $gd.Name; Name = $d.Name; Num = ($d.Name -split '-')[0]; Status = $status; Deps = $deps }
    }
}
$plans = @($plans)
if (-not $plans) { 'No plans found.'; return }
$done = @{}; foreach ($p in $plans) { if ($p.Group -like 'done-*') { $done[$p.Num] = $true } }

$branches = @{}
foreach ($b in @(git branch --list 'plan/*' --format='%(refname:short)' 2>$null)) { if ($b -match '^plan/(\d{3})') { $branches[$Matches[1]] = $b } }
$prs = @{}
. "$PSScriptRoot/gh-cache.ps1"
if (Get-Command gh -ErrorAction SilentlyContinue) {
    $out = Get-GhCached 'prs' 50 @('pr','list','--state','open','--limit','50','--json','number,title,headRefName,reviewDecision,isDraft,statusCheckRollup')
    if ($LASTEXITCODE -eq 0 -and $out) {
        foreach ($pr in ($out | ConvertFrom-Json)) {
            if ($pr.headRefName -match '^plan/(\d{3})') {
                $ck = @($pr.statusCheckRollup)
                $bad = @($ck | Where-Object { ($_.conclusion -in 'FAILURE', 'TIMED_OUT', 'CANCELLED') -or ($_.state -in 'FAILURE', 'ERROR') }).Count
                $pend = @($ck | Where-Object { (($_.status) -and ($_.status -ne 'COMPLETED')) -or ($_.state -eq 'PENDING') }).Count
                $c = if (-not $ck.Count) { 'no-checks' } elseif ($bad) { 'failing' } elseif ($pend) { 'pending' } else { 'passing' }
                $prs[$Matches[1]] = '#{0} {1}' -f $pr.number, $c
            }
        }
    }
}
# Date (MM-dd) of the newest "### yyyy-mm-dd" heading in the plan's task log, or "-" when it has none.
function Get-LastLog([string]$Name) {
    $lp = Join-Path $Repo "documentation/plan-tasks/$Name/log.md"
    if (-not (Test-Path -LiteralPath $lp)) { return '-' }
    $last = ''; $short = '-'
    foreach ($l in [IO.File]::ReadLines($lp)) {
        if ($l -match '^###\s+(\d{4})-(\d{2})-(\d{2})') {
            $full = "$($Matches[1])-$($Matches[2])-$($Matches[3])"
            if ($full -gt $last) { $last = $full; $short = "$($Matches[2])-$($Matches[3])" }
        }
    }
    return $short
}
$open = @($plans | Where-Object { $_.Group -eq 'not-done' })
$order = @{ 'in-progress' = 0; 'approved' = 1; 'draft' = 2; 'abandoned' = 4 }
'{0,-34} {1,-12} {2,-6} {3,-16} {4}' -f 'PLAN', 'STATUS', 'LOG', 'PR', 'READY TO START'
foreach ($p in ($open | Sort-Object @{ Expression = { if ($order.ContainsKey($_.Status)) { $order[$_.Status] } else { 3 } } }, Name)) {
    $br = Get-LastLog $p.Name
    $pr = if ($prs.ContainsKey($p.Num)) { $prs[$p.Num] } else { '-' }
    $waits = @($p.Deps | Where-Object { -not $done.ContainsKey($_) })
    $ready = if ($p.Status -eq 'in-progress') { 'started' } elseif ($p.Status -eq 'abandoned') { '-' } elseif ($waits.Count) { 'waits ' + ($waits -join ',') } else { 'ready' }
    $nm = if ($p.Name.Length -gt 34) { $p.Name.Substring(0, 33) + '~' } else { $p.Name }
    '{0,-34} {1,-12} {2,-6} {3,-16} {4}' -f $nm, $p.Status, $br, $pr, $ready
}


