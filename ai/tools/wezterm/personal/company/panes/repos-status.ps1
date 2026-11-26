# One row per company repo (main checkout): branch, uncommitted changes, ahead/behind its upstream, number of task worktrees.
# Local git only (no fetch, no network).
param([string]$Root = (Join-Path $HOME 'source/repos/Claude'))
$repos = 'Membership', 'Stock', 'Ticketing'
'{0,-11} {1,-26} {2,-9} {3,-7} {4,-8} {5}' -f 'REPO', 'BRANCH', 'DIRTY', 'AHEAD', 'BEHIND', 'WORKTREES'
$totalWt = 0
foreach ($r in $repos) {
    $p = Join-Path $Root $r
    if (-not (Test-Path -LiteralPath (Join-Path $p '.git'))) { '{0,-11} not found at {1}' -f $r, $p; continue }
    $branch = (git -C $p branch --show-current 2>$null)
    if (-not $branch) { $branch = '(detached)' }
    if ($branch.Length -gt 25) { $branch = $branch.Substring(0, 24) + '>' }
    $dirty = @(git -C $p status --porcelain 2>$null).Count
    $lr = @((git -C $p rev-list --left-right --count '@{u}...HEAD' 2>$null) -split '\s+')
    $behind = if ($lr.Count -ge 2) { [int]$lr[0] } else { 0 }
    $ahead = if ($lr.Count -ge 2) { [int]$lr[1] } else { 0 }
    $wt = [Math]::Max(0, @(git -C $p worktree list 2>$null).Count - 1)
    $totalWt += $wt
    '{0,-11} {1,-26} {2,-9} {3,-7} {4,-8} {5} worktrees' -f $r, $branch, ($dirty.ToString() + ' dirty'), ('+' + $ahead), ('-' + $behind), $wt
}
''
'{0} task worktrees in total (see REVIEW for the ones with changes)' -f $totalWt
