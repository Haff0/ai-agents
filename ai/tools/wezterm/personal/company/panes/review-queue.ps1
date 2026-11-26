# Review queue for the company repos: task worktree branches that are ahead of their integration branch, or have uncommitted
# changes on a recently active branch. The integration branch is whatever the repo's main checkout has checked out
# (dev for Membership, dev-generic-mobile for Stock, dev-generic-ticket for Ticketing); origin/<branch> is used when it exists.
# Dirty worktrees with no commit for -MaxAgeDays are leftovers: counted and hidden. Local git only (no fetch).
param([string]$Root = (Join-Path $HOME 'source/repos/Claude'), [int]$MaxAgeDays = 30)
$repos = 'Membership', 'Stock', 'Ticketing'
$rows = @(); $stale = 0
foreach ($repo in $repos) {
    $main = Join-Path $Root $repo
    if (-not (Test-Path -LiteralPath (Join-Path $main '.git'))) { continue }
    $baseBranch = git -C $main branch --show-current 2>$null
    if (-not $baseBranch) { continue }
    git -C $main rev-parse --verify --quiet "refs/remotes/origin/$baseBranch" *> $null
    $base = if ($LASTEXITCODE -eq 0) { "origin/$baseBranch" } else { $baseBranch }
    $mainFull = [IO.Path]::GetFullPath($main).TrimEnd('\', '/')
    $p = $null; $b = $null
    foreach ($line in (@(git -C $main worktree list --porcelain 2>$null) + '')) {
        if ($line -like 'worktree *') { $p = $line.Substring(9); $b = '(detached)' }
        elseif ($line -like 'branch *') { $b = $line.Substring(7) -replace 'refs/heads/', '' }
        elseif ($line -eq '' -and $p) {
            if ([IO.Path]::GetFullPath($p).TrimEnd('\', '/') -ne $mainFull) {
                $dirty = @(git -C $p status --porcelain 2>$null).Count
                $lr = @((git -C $p rev-list --left-right --count "$base...HEAD" 2>$null) -split '\s+')
                $behind = if ($lr.Count -ge 2) { [int]$lr[0] } else { 0 }
                $ahead = if ($lr.Count -ge 2) { [int]$lr[1] } else { 0 }
                $ct = [long](git -C $p log -1 --format=%ct 2>$null)
                $days = ((Get-Date) - [DateTimeOffset]::FromUnixTimeSeconds($ct).LocalDateTime).TotalDays
                $age = git -C $p log -1 --format=%cr 2>$null
                if ($ahead -gt 0 -or ($dirty -gt 0 -and $days -le $MaxAgeDays)) {
                    $stat = (git -C $p diff --shortstat "$base...HEAD" 2>$null) | Out-String
                    $f = 0; $i = 0; $d = 0
                    if ($stat -match '(\d+) files? changed') { $f = [int]$Matches[1] }
                    if ($stat -match '(\d+) insertions?') { $i = [int]$Matches[1] }
                    if ($stat -match '(\d+) deletions?') { $d = [int]$Matches[1] }
                    $rows += [pscustomobject]@{ Repo = $repo; Base = $baseBranch; Branch = $b; Ahead = $ahead; Behind = $behind; Dirty = $dirty; Age = $age; Files = $f; Add = $i; Del = $d }
                }
                elseif ($dirty -gt 0) { $stale++ }
            }
            $p = $null
        }
    }
}
if (-not $rows) { 'Nothing to review: no task branch ahead of its integration branch and no recent uncommitted changes.' }
else {
    '{0,-11} {1,-34} {2,6} {3,7} {4,9} {5,9}  {6,-14} {7}' -f 'REPO', 'BRANCH', 'AHEAD', 'BEHIND', 'DIRTY', 'FILES', 'LINES', 'LAST COMMIT'
    foreach ($r in ($rows | Sort-Object Repo, @{ Expression = 'Ahead'; Descending = $true })) {
        $big = if (($r.Add + $r.Del) -gt 1000) { ' large' } else { '' }
        $name = if ($r.Branch.Length -gt 33) { $r.Branch.Substring(0, 32) + '>' } else { $r.Branch }
        '{0,-11} {1,-34} {2,6} {3,7} {4,9} {5,9}  {6,-14} {7}' -f $r.Repo, $name, ('+' + $r.Ahead), ('-' + $r.Behind), ($r.Dirty.ToString() + ' dirty'), ($r.Files.ToString() + ' files'), ('+' + $r.Add + ' -' + $r.Del + $big), $r.Age
    }
    '{0} branch(es) to review (+ahead / -behind the integration branch of each repo)' -f $rows.Count
}
if ($stale) { '({0} old worktree(s) hidden: uncommitted changes but no commit for {1}+ days)' -f $stale, $MaxAgeDays }
