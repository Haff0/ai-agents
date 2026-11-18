# One-screen digest of what needs the reviewer right now. It also writes state\attention.json (counts per workspace) that
# ~/.wezterm.lua reads to put "!N" next to workspaces that need you.
param([string]$Repo)
Set-Location $Repo
$attention = New-Object System.Collections.Generic.List[string]
$counts = @{ dash = 0; review = 0; manage = 0; ba = 0; ops = 0 }
function Att([string]$ws, [string]$text) { $attention.Add($text); $script:counts[$ws]++ }
function Row($label, $text) { '{0,-9} {1}' -f $label, $text }
$recentDays = 30

# Worktrees
$ahead = 0; $dirtyBranches = 0
$p = $null; $b = $null
foreach ($line in (@(git -C $Repo worktree list --porcelain) + '')) {
    if ($line -like 'worktree *') { $p = $line.Substring(9); $b = '(detached)' }
    elseif ($line -like 'branch *') { $b = $line.Substring(7) -replace 'refs/heads/', '' }
    elseif ($line -eq '' -and $p) {
        if ($b -ne 'main') {
            $lr = @((git -C $p rev-list --left-right --count 'main...HEAD' 2>$null) -split '\s+')
            if ([int]$lr[1] -gt 0) { $ahead++ }
            $ct = [long](git -C $p log -1 --format=%ct 2>$null)
            $recent = ((Get-Date) - [DateTimeOffset]::FromUnixTimeSeconds($ct).LocalDateTime).TotalDays -le $recentDays
            if ($recent -and (git -C $p status --porcelain | Measure-Object).Count -gt 0) { $dirtyBranches++ }
        }
        $p = $null
    }
}
Row 'REVIEW' ('{0} branch(es) ahead of main, {1} recent with uncommitted changes' -f $ahead, $dirtyBranches)
if ($ahead -gt 0) { Att 'review' "$ahead branch(es) waiting for review" }

# Repo root: unpushed commits and uncommitted files
$unpushed = [int](git -C $Repo rev-list --count 'origin/main..main' 2>$null)
$rootDirty = (git -C $Repo status --porcelain | Measure-Object).Count
Row 'GIT' ('main: {0} commit(s) not pushed, {1} uncommitted file(s)' -f $unpushed, $rootDirty)
if ($unpushed -gt 0) { Att 'dash' "main has $unpushed commit(s) not pushed" }
if ($rootDirty -gt 0) { Att 'dash' "$rootDirty uncommitted file(s) in the repo root" }

# Plans by progress group
$pl = Join-Path $Repo 'documentation/plans'
$cnt = foreach ($g in 'done-verified', 'done-unverified', 'not-done') { @(Get-ChildItem -LiteralPath (Join-Path $pl $g) -Directory -ErrorAction SilentlyContinue).Count }
Row 'PLANS' ('{0} verified | {1} done, not verified | {2} not done' -f $cnt[0], $cnt[1], $cnt[2])

# CI + PRs
. "$PSScriptRoot/gh-cache.ps1"
if (Get-Command gh -ErrorAction SilentlyContinue) {
    $out = Get-GhCached 'runs' 50 @('run','list','--limit','50','--json','workflowName,conclusion,status,headBranch,createdAt')
    if ($LASTEXITCODE -eq 0 -and $out) {
        $latest = ($out | ConvertFrom-Json | Select-Object -First 30) | Group-Object workflowName | ForEach-Object {
            $r = $_.Group[0]; $c = if ($r.status -eq 'completed') { $r.conclusion } else { $r.status }
            if ($c -eq 'failure') { Att 'ops' "CI failing: $($_.Name)" }
            '{0} {1}' -f $_.Name, $c
        }
        Row 'CI' ($latest -join ' | ')
    }
    else { Row 'CI' 'gh run list unavailable' }
    $out = Get-GhCached 'prs' 50 @('pr','list','--state','open','--limit','50','--json','number,title,headRefName,reviewDecision,isDraft,statusCheckRollup')
    if ($LASTEXITCODE -eq 0 -and $out) {
        $prs = @($out | ConvertFrom-Json)
        $need = @($prs | Where-Object { $_.reviewDecision -ne 'APPROVED' }).Count
        Row 'PRS' ('{0} open, {1} not approved' -f $prs.Count, $need)
        if ($need -gt 0) { Att 'manage' "$need PR(s) not approved" }
    }
    else { Row 'PRS' 'gh pr list unavailable' }
}
else { Row 'CI' 'gh CLI not installed' }

# AI audit
$dirName = if ($env:AI_SHELL_AUDIT_DIR) { $env:AI_SHELL_AUDIT_DIR } else { Join-Path $env:LOCALAPPDATA 'AiKit\audit' }
$f = Join-Path $dirName ((Get-Date -Format 'yyyy-MM-dd') + '.jsonl')
if (Test-Path -LiteralPath $f) {
    $recs = @(Get-Content -LiteralPath $f | ForEach-Object { try { $_ | ConvertFrom-Json } catch { } } | Where-Object { $_.type -eq 'command' })
    $w = @($recs | Where-Object { $_.decision -eq 'warned' }).Count
    $bl = @($recs | Where-Object { $_.decision -eq 'blocked' }).Count
    Row 'AUDIT' ('{0} AI commands today, {1} warned, {2} blocked' -f $recs.Count, $w, $bl)
    if ($w + $bl -gt 0) { Att 'review' "$($w + $bl) AI command(s) warned or blocked today" }
}
else { Row 'AUDIT' 'no AI commands today' }

# Docker
if (Get-Process 'Docker Desktop' -ErrorAction SilentlyContinue) {
    $all = @(docker ps -a --format '{{.Names}}|{{.Status}}' 2>$null)
    $up = @($all | Where-Object { $_ -match '\|Up' }).Count
    $unhealthy = @($all | Where-Object { $_ -match 'unhealthy|Restarting' })
    Row 'DOCKER' ('{0} running, {1} stopped, {2} unhealthy' -f $up, ($all.Count - $up), $unhealthy.Count)
    foreach ($u in $unhealthy) { Att 'ops' ('container ' + ($u -split '\|')[0] + ' is unhealthy') }
}
else { Row 'DOCKER' 'Docker Desktop is not running' }

# IIS (only when installed)
$w3svc = Get-Service W3SVC -ErrorAction SilentlyContinue
if ($w3svc) {
    $workers = @(Get-Process w3wp -ErrorAction SilentlyContinue).Count
    Row 'IIS' ('W3SVC {0}, {1} worker process(es)' -f $w3svc.Status.ToString().ToLower(), $workers)
    if ($w3svc.Status -ne 'Running') { Att 'ops' 'IIS (W3SVC) is not running' }
}

''
if ($attention.Count -eq 0) { 'All clear: nothing needs you right now.' }
else {
    'Needs attention:'
    foreach ($a in $attention) { '  ! ' + $a }
}

# Hand the counts to the terminal (best effort: never fail the pane because of this).
try {
    $stateDir = Join-Path $env:LOCALAPPDATA 'AiKit\state'
    New-Item -ItemType Directory -Force -Path $stateDir | Out-Null
    $json = [ordered]@{ epoch = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds(); counts = $counts } | ConvertTo-Json -Compress
    [IO.File]::WriteAllText((Join-Path $stateDir 'attention.json'), $json, [Text.UTF8Encoding]::new($false))
}
catch { }

