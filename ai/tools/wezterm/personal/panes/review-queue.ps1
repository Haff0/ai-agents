# Review queue: worktree branches that are ahead of main, or have uncommitted changes on a recently active branch, with
# what each changed against main (files, lines added/removed). Dirty worktrees with no commit for -MaxAgeDays are
# leftovers, not review work: they are counted and hidden.
param([string]$Repo, [int]$MaxAgeDays = 30)
$rows = @(); $stale = 0
$p = $null; $b = $null
foreach ($line in (@(git -C $Repo worktree list --porcelain) + '')) {
    if ($line -like 'worktree *') { $p = $line.Substring(9); $b = '(detached)' }
    elseif ($line -like 'branch *') { $b = $line.Substring(7) -replace 'refs/heads/', '' }
    elseif ($line -eq '' -and $p) {
        if ($b -ne 'main') {
            $dirty = (git -C $p status --porcelain | Measure-Object).Count
            $lr = @((git -C $p rev-list --left-right --count 'main...HEAD' 2>$null) -split '\s+')
            $behind = [int]$lr[0]; $ahead = [int]$lr[1]
            $ct = [long](git -C $p log -1 --format=%ct 2>$null)
            $days = ((Get-Date) - [DateTimeOffset]::FromUnixTimeSeconds($ct).LocalDateTime).TotalDays
            $age = git -C $p log -1 --format=%cr 2>$null
            if ($ahead -gt 0 -or ($dirty -gt 0 -and $days -le $MaxAgeDays)) {
                $stat = (git -C $p diff --shortstat 'main...HEAD' 2>$null) | Out-String
                $f = 0; $i = 0; $d = 0
                if ($stat -match '(\d+) files? changed') { $f = [int]$Matches[1] }
                if ($stat -match '(\d+) insertions?') { $i = [int]$Matches[1] }
                if ($stat -match '(\d+) deletions?') { $d = [int]$Matches[1] }
                $rows += [pscustomobject]@{ Branch = $b; Ahead = $ahead; Behind = $behind; Dirty = $dirty; Age = $age; Files = $f; Add = $i; Del = $d }
            }
            elseif ($dirty -gt 0) { $stale++ }
        }
        $p = $null
    }
}
if (-not $rows) { 'Nothing to review: no branch ahead of main and no recent uncommitted changes.' }
else {
    '{0,-28} {1,6} {2,7} {3,9} {4,9}  {5,-14} {6}' -f 'BRANCH', 'AHEAD', 'BEHIND', 'DIRTY', 'FILES', 'LINES', 'LAST COMMIT'
    foreach ($r in ($rows | Sort-Object Ahead -Descending)) {
        $big = if (($r.Add + $r.Del) -gt 1000) { ' large' } else { '' }
        '{0,-28} {1,6} {2,7} {3,9} {4,9}  {5,-14} {6}' -f $r.Branch, ('+' + $r.Ahead), ('-' + $r.Behind), ($r.Dirty.ToString() + ' dirty'), ($r.Files.ToString() + ' files'), ('+' + $r.Add + ' -' + $r.Del + $big), $r.Age
    }
    '{0} branch(es) to review' -f $rows.Count
}
if ($stale) { '({0} old worktree(s) hidden: uncommitted changes but no commit for {1}+ days)' -f $stale, $MaxAgeDays }
