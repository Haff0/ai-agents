<#
.SYNOPSIS
  Stages, regroups plans, commits and pushes documentation files to origin/main in one call.
.DESCRIPTION
  Implements the standing rule of ai/rules/worktree.md for the docs dir, plus the plan-groups step of
  ai/rules/plan-groups.md, with no AI subagent:
    1. checks: Git root, branch is main, origin exists, every path is inside the docs dir;
    2. stages the given paths;
    3. for plans among them, runs plan-groups.py --only <ids> --apply (refuses if it would touch files outside
       the docs dir or files with someone else's uncommitted changes; the script rolls back on failure);
    4. commits only the task's paths (never `git add -A`), fetches, rebases if origin is ahead, refuses to push if
       unpushed commits contain files outside the docs dir, pushes (never --force).
  -LogFile is kept for backward compatibility (no second "record publish result" commit is created).
  Prints one JSON object. Exit 1 with {"ok":false,"error":...} when it stops; nothing is pushed in that case.
.EXAMPLE
  pwsh -NoProfile -File ai/tools/Publish-Docs.ps1 -Paths <plan-folder>,<task-log-folder> -Message "docs(NNN): phase 1"
#>
param(
    [Parameter(Mandatory)][string[]]$Paths,
    [Parameter(Mandatory)][string]$Message,
    [string]$LogFile,
    [switch]$NoPush,
    [switch]$SkipPlanGroups,
    [string]$Root
)
. (Join-Path $PSScriptRoot 'lib/Common.ps1')

# 'pwsh -File' passes -Paths a,b as one string; accept both forms.
$Paths = @($Paths | ForEach-Object { $_ -split ',' } | Where-Object { $_.Trim() } | ForEach-Object { $_.Trim() })

function Stop-Publish([string]$msg) { throw $msg }

function ConvertTo-RepoRel([string]$root, [string]$p) {
    $full = if ([IO.Path]::IsPathRooted($p)) { $p } else { Join-Path $root $p }
    $rel = [IO.Path]::GetRelativePath($root, [IO.Path]::GetFullPath($full)).Replace('\', '/')
    return $rel.TrimEnd('/')
}

try {
    $Root = Get-RepoRoot $Root
    $cfg = Get-ProjectConfig $Root
    $docs = $cfg.paths.docsDir
    $plans = $cfg.paths.plansDir
    $g = { param($a, [switch]$AllowFail) Invoke-Git -Root $Root -GitArgs $a -AllowFail:$AllowFail }

    # 1. checks
    $branch = (& $g @('branch', '--show-current')).Lines -join ''
    if ($branch -ne 'main') { Stop-Publish "Checkout is on '$branch', not main. Docs are published from main (ai/rules/worktree.md); not switching branches for you." }
    if ((& $g @('remote', 'get-url', 'origin') -AllowFail).Code -ne 0) { Stop-Publish "No 'origin' remote." }

    $rels = @($Paths | ForEach-Object { ConvertTo-RepoRel $Root $_ } | Select-Object -Unique)
    foreach ($r in $rels) {
        if ($r -ne $docs -and -not $r.StartsWith("$docs/")) { Stop-Publish "'$r' is outside '$docs/'. This script publishes documentation only; code goes through a worktree." }
    }
    $logRel = if ($LogFile) { ConvertTo-RepoRel $Root $LogFile } else { $null }
    if ($logRel -and -not $logRel.StartsWith("$docs/")) { Stop-Publish "-LogFile must be inside '$docs/'." }

    # 2. stage
    $existing = @($rels | Where-Object { Test-Path -LiteralPath (Join-Path $Root $_) })
    $gone = @($rels | Where-Object { -not (Test-Path -LiteralPath (Join-Path $Root $_)) })
    if ($existing.Count -gt 0) { [void](& $g (@('add', '--') + $existing)) }
    if ($gone.Count -gt 0) { [void](& $g (@('add', '-A', '--') + $gone) -AllowFail) }
    $ownSet = @{}
    $rels | ForEach-Object { $ownSet[$_] = $true }

    # 3. plan-groups for the plans in this change
    $pg = [ordered]@{ ran = $false; moved = @(); edited = @(); plans = @() }
    $extra = @()
    $ids = @()
    if (-not $SkipPlanGroups) {
        $ids = @($rels | ForEach-Object {
                if ($_ -match "^$([regex]::Escape($plans))/(?:(?:done-verified|done-unverified|not-done)/)?(\d{3}-[^/]+)") { $Matches[1] }
            } | Select-Object -Unique)
        if ($ids.Count -gt 0) {
            $py = (Get-Command python -ErrorAction SilentlyContinue) ?? (Get-Command py -ErrorAction SilentlyContinue)
            if (-not $py) { Stop-Publish 'python not found (needed for ai/tools/plan-groups.py).' }
            $pgScript = Join-Path $PSScriptRoot 'plan-groups.py'
            $idArg = $ids -join ','
            Push-Location $Root
            try {
                $dry = & $py.Source $pgScript --only $idArg --json 2>&1
                if ($LASTEXITCODE -ne 0) { Stop-Publish "plan-groups dry run failed: $($dry -join ' | ')" }
                $plan = ($dry | Select-Object -Last 1) | ConvertFrom-Json
                $pg.ran = $true
                $pg.plans = $ids
                $moveFiles = @($plan.moves | ForEach-Object { $_[0]; $_[1] })
                if ($moveFiles.Count -gt 0) {
                    $touch = @($moveFiles + @($plan.edits)) | Select-Object -Unique
                    $outside = @($touch | Where-Object { -not $_.StartsWith("$docs/") })
                    if ($outside.Count -gt 0) { Stop-Publish "plan-groups would modify files outside '$docs/' (not publishing): $($outside -join ', '). Run it by hand and review." }
                    $dirty = @((& $g @('diff', '--name-only')).Lines + (& $g @('diff', '--cached', '--name-only')).Lines) | Select-Object -Unique
                    $foreign = @($touch | Where-Object {
                            $t = $_
                            ($dirty -contains $t) -and -not ($rels | Where-Object { $t -eq $_ -or $t.StartsWith("$_/") })
                        })
                    if ($foreign.Count -gt 0) { Stop-Publish "plan-groups would touch files that have uncommitted changes outside this task: $($foreign -join ', '). Commit or stash them first." }
                    $res = & $py.Source $pgScript --only $idArg --apply --json 2>&1
                    if ($LASTEXITCODE -ne 0) { Stop-Publish "plan-groups --apply failed and was rolled back: $($res -join ' | ')" }
                    $applied = ($res | Select-Object -Last 1) | ConvertFrom-Json
                    $pg.moved = @($applied.moves | ForEach-Object { "$($_[0]) -> $($_[1])" })
                    $pg.edited = @($applied.edits)
                    $extra = @($applied.moves | ForEach-Object { $_[0]; $_[1] }) + @($applied.edits)
                    if (@($applied.edits).Count -gt 0) { [void](& $g (@('add', '--') + @($applied.edits))) }
                }
            } finally { Pop-Location }
        }
    }

    # A plan folder may already have been moved (earlier run or by hand): always include where each plan lives now.
    foreach ($id in $ids) {
        foreach ($loc in @("$plans/done-verified/$id", "$plans/done-unverified/$id", "$plans/not-done/$id", "$plans/$id")) {
            if (Test-Path -LiteralPath (Join-Path $Root $loc)) {
                [void](& $g @('add', '--', $loc))
                $extra += $loc
            }
        }
    }

    # 4. commit only this task's paths
    $spec = @(($existing + $extra) | Where-Object { $_ } | Select-Object -Unique | Where-Object {
            ((& $g @('ls-files', '--error-unmatch', '--', $_) -AllowFail).Code -eq 0) -or ((& $g @('cat-file', '-e', "HEAD:$_") -AllowFail).Code -eq 0)
        })
    # Deleted paths only count while HEAD still has them (a folder moved by an earlier run is already gone from HEAD).
    $goneKnown = @($gone | Where-Object { (& $g @('cat-file', '-e', "HEAD:$_") -AllowFail).Code -eq 0 })
    $spec = @($spec + $goneKnown) | Select-Object -Unique
    if ($spec.Count -eq 0) { Stop-Publish 'Nothing to commit: none of the given paths exist or are known to git.' }
    $commit = & $g (@('commit', '-m', $Message, '--') + $spec) -AllowFail
    $committed = ($commit.Code -eq 0)
    if (-not $committed -and ($commit.Lines -join ' ') -notmatch 'nothing (added )?to commit|no changes added') {
        Stop-Publish "git commit failed: $($commit.Lines -join ' | ')"
    }
    $hash = (& $g @('rev-parse', '--short', 'HEAD')).Lines -join ''

    $push = [ordered]@{ attempted = $false; ok = $null; detail = '' }
    if (-not $NoPush) {
        [void](& $g @('fetch', 'origin'))
        $behind = [int](& $g @('rev-list', '--count', 'main..origin/main')).Lines[0]
        if ($behind -gt 0) {
            $pull = & $g @('pull', '--rebase', '--autostash', 'origin', 'main') -AllowFail
            if ($pull.Code -ne 0) { Stop-Publish "pull --rebase failed, resolve by hand (nothing pushed): $($pull.Lines -join ' | ')" }
            $hash = (& $g @('rev-parse', '--short', 'HEAD')).Lines -join ''
        }
        $files = @((& $g @('log', '--name-only', '--format=', 'origin/main..main')).Lines | Where-Object { $_ } | Select-Object -Unique)
        $bad = @($files | Where-Object { -not $_.StartsWith("$docs/") })
        if ($bad.Count -gt 0) { Stop-Publish "Unpushed commits contain files outside '$docs/' (not pushing): $($bad -join ', ')" }
        $push.attempted = $true
        $p = & $g @('push', 'origin', 'main') -AllowFail
        $push.ok = ($p.Code -eq 0)
        $push.detail = ($p.Lines | Where-Object { $_ -match '\.\.|rejected|error|fatal|Everything up-to-date' }) -join ' | '
        if (-not $push.ok) { $push.detail = $p.Lines -join ' | ' }
    }

    [pscustomobject]@{
        ok = $true; committed = $committed; head = $hash; planGroups = $pg; push = $push; logRecorded = $false
    } | ConvertTo-Json -Depth 5 -Compress
    if ($push.attempted -and -not $push.ok) { exit 1 }
} catch {
    [pscustomobject]@{ ok = $false; error = $_.Exception.Message } | ConvertTo-Json -Compress
    exit 1
}
