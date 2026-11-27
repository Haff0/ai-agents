# Run up to 4 independent implementation workers at once, one task worktree each, and print one JSON report.
# Wraps Invoke-AiWorker.ps1 (which runs ONE worker); every rule of that script still applies to each job (own worktree
# on its own branch, depth 1, no push, registry.local.json launch facts). Plan 080, Phase 2.
#
#   pwsh -NoProfile -File ai/tools/Invoke-AiWorkerBatch.ps1 -JobsFile jobs.json [-MaxParallel 3] [-Commit] [-DryRun]
#
# jobs.json:
#   { "maxParallel": 3,
#     "jobs": [ { "id": "api", "target": "codex-agent", "worktree": "worktree/wt-<Repo>/<slug>", "promptFile": "api.md",
#                 "tier": "T2", "model": null, "timeoutSec": 1800, "commitMessage": "One line, no attribution" } ] }
#   worktree is relative to the repo root; promptFile is relative to the jobs file. Both may be absolute.
#
# Checked before anything starts (a bad job file runs nothing): 1 to 4 jobs, unique ids, unique worktrees (two workers
# never share a worktree), prompt file and worktree exist, no AI_CALL_DEPTH >= 1.
# -Commit: after the workers finish, each job that succeeded and changed files is staged and committed with its
#   commitMessage (required for every job when -Commit is used). Codex cannot run `git commit` in its sandbox, so the
#   orchestrator does it here; the `.ai-worker-*-last.md` reply file is left out. Nothing is ever pushed.
# Each report entry has `changed` (git status --short, so new files show; the worker's own diffStat cannot see them).
# Exit code 0 when every job is ok, 1 otherwise. The report is data: read each diff before trusting a job.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$JobsFile,
    [ValidateRange(1, 4)][int]$MaxParallel,
    [switch]$Commit,
    [switch]$DryRun
)
$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$worker = Join-Path $PSScriptRoot 'Invoke-AiWorker.ps1'
$hardMax = 4
. (Join-Path $PSScriptRoot 'git\lib\GitGateway.ps1')   # Invoke-GatedGit: workspace scripts never call git directly (ai/rules/git-gateway.md)

function Stop-Batch([string]$Message) {
    [Console]::Out.WriteLine(([ordered]@{ ok = $false; error = $Message; jobs = @() } | ConvertTo-Json -Compress))
    exit 1
}

if ([int]($env:AI_CALL_DEPTH) -ge 1) { Stop-Batch 'nested call refused (AI_CALL_DEPTH >= 1)' }
if (-not (Test-Path -LiteralPath $JobsFile)) { Stop-Batch "jobs file not found: $JobsFile" }
$jobsDir = Split-Path -Parent (Resolve-Path -LiteralPath $JobsFile).Path
try { $doc = Get-Content -Raw -Encoding UTF8 -LiteralPath $JobsFile | ConvertFrom-Json } catch { Stop-Batch "jobs file is not valid JSON: $($_.Exception.Message)" }
$list = @($doc.jobs)
if ($list.Count -lt 1) { Stop-Batch 'no jobs' }
if ($list.Count -gt $hardMax) { Stop-Batch "at most $hardMax jobs at once, got $($list.Count)" }

$jobs = @()
$seenIds = @{}; $seenWt = @{}
foreach ($j in $list) {
    $id = [string]$j.id
    if ($id -notmatch '^[A-Za-z0-9._-]{1,40}$') { Stop-Batch "job id must be 1-40 of letters, digits, . _ - : '$id'" }
    if ($seenIds.ContainsKey($id)) { Stop-Batch "duplicate job id: $id" }
    $seenIds[$id] = $true
    foreach ($f in 'target', 'worktree', 'promptFile') { if (-not $j.$f) { Stop-Batch "job '$id': missing $f" } }
    if ([string]$j.target -notmatch '^[A-Za-z0-9_-]+$') { Stop-Batch "job '$id': bad target name" }
    $wtPath = if ([IO.Path]::IsPathRooted([string]$j.worktree)) { [string]$j.worktree } else { Join-Path $repoRoot ([string]$j.worktree) }
    if (-not (Test-Path -LiteralPath $wtPath)) { Stop-Batch "job '$id': worktree not found: $($j.worktree)" }
    $wtPath = (Resolve-Path -LiteralPath $wtPath).Path.TrimEnd('\', '/')
    if ($seenWt.ContainsKey($wtPath.ToLowerInvariant())) { Stop-Batch "job '$id': worktree already used by job '$($seenWt[$wtPath.ToLowerInvariant()])': one worker per worktree" }
    $seenWt[$wtPath.ToLowerInvariant()] = $id
    $promptPath = if ([IO.Path]::IsPathRooted([string]$j.promptFile)) { [string]$j.promptFile } else { Join-Path $jobsDir ([string]$j.promptFile) }
    if (-not (Test-Path -LiteralPath $promptPath)) { Stop-Batch "job '$id': prompt file not found: $($j.promptFile)" }
    if ($j.tier -and [string]$j.tier -notin 'T1', 'T2', 'T3', 'T4') { Stop-Batch "job '$id': tier must be T1-T4" }
    $msg = [string]$j.commitMessage
    if ($Commit -and [string]::IsNullOrWhiteSpace($msg)) { Stop-Batch "job '$id': -Commit needs commitMessage" }
    if ($msg -match '[\r\n]') { Stop-Batch "job '$id': commitMessage must be one line" }
    $jobs += [pscustomobject]@{
        Id = $id; Target = [string]$j.target; Worktree = $wtPath; Prompt = (Resolve-Path -LiteralPath $promptPath).Path
        Tier = [string]$j.tier; Model = [string]$j.model; Timeout = $(if ($j.timeoutSec) { [int]$j.timeoutSec } else { 1800 }); Message = $msg
    }
}

$parallel = if ($PSBoundParameters.ContainsKey('MaxParallel')) { $MaxParallel } elseif ($doc.maxParallel) { [Math]::Clamp([int]$doc.maxParallel, 1, $hardMax) } else { [Math]::Min($jobs.Count, 3) }
$sw = [Diagnostics.Stopwatch]::StartNew()

$results = $jobs | ForEach-Object -ThrottleLimit $parallel -Parallel {
    $job = $_
    $workerArgs = @('-NoProfile', '-File', $using:worker, '-Target', $job.Target, '-Worktree', $job.Worktree, '-PromptFile', $job.Prompt, '-TimeoutSec', $job.Timeout)
    if ($job.Tier) { $workerArgs += @('-Tier', $job.Tier) }
    if ($job.Model) { $workerArgs += @('-Model', $job.Model) }
    if ($using:DryRun) { $workerArgs += '-DryRun' }
    $start = [Diagnostics.Stopwatch]::StartNew()
    $lines = @(& pwsh @workerArgs 2>&1)
    $json = $lines | Where-Object { $_ -is [string] -and $_.TrimStart().StartsWith('{') } | Select-Object -Last 1
    $parsed = $null
    if ($json) { try { $parsed = $json | ConvertFrom-Json } catch { } }
    [pscustomobject]@{ Job = $job; Parsed = $parsed; Raw = (($lines | ForEach-Object { "$_" }) -join "`n"); Ms = $start.ElapsedMilliseconds }
}

$report = @()
foreach ($r in $results) {
    $job = $r.Job; $p = $r.Parsed
    $ok = if ($p) { if ($DryRun) { [bool]$p.dryRun } else { [bool]$p.ok } } else { $false }
    $errText = if (-not $p) { 'worker printed no JSON: ' + $r.Raw.Substring(0, [Math]::Min(300, $r.Raw.Length)) } elseif ($p.error) { [string]$p.error } else { $null }
    $sha = $null
    $changed = @()
    if (-not $DryRun -and (Test-Path -LiteralPath $job.Worktree)) {
        $changed = @(Invoke-GatedGit -Root $job.Worktree -GitArgs 'status', '--short' 2>$null | Where-Object { $_ -notmatch ' \.ai-worker-.*-last\.md$' })
    }
    if ($Commit -and $ok -and -not $DryRun) {
        try {
            Invoke-GatedGit -Root $job.Worktree -GitArgs 'add', '-A', '--', '.', ':!.ai-worker-*-last.md' 2>&1 | Out-Null
            Invoke-GatedGit -Root $job.Worktree -GitArgs 'diff', '--cached', '--quiet' 2>&1 | Out-Null
            if ($LASTEXITCODE -ne 0) {
                Invoke-GatedGit -Root $job.Worktree -GitArgs 'commit', '-q', '-m', $job.Message 2>&1 | Out-Null
                if ($LASTEXITCODE -ne 0) { throw "git commit exited $LASTEXITCODE" }
                $sha = (Invoke-GatedGit -Root $job.Worktree -GitArgs 'rev-parse', '--short', 'HEAD')
            }
            else { $sha = 'nothing-to-commit' }
        }
        catch { $sha = "failed: $($_.Exception.Message)"; $ok = $false; $errText = 'commit step failed' }
    }
    $report += [ordered]@{
        id = $job.Id; target = $job.Target; worktree = $job.Worktree; ok = $ok
        exitCode = $(if ($p) { $p.exitCode } else { $null }); durationMs = $r.Ms
        lastMessageFile = $(if ($p) { $p.lastMessageFile } else { $null })
        diffStat = $(if ($p) { $p.diffStat } else { $null }); changed = $changed; commit = $sha; error = $errText
        dryRun = $(if ($DryRun) { $p } else { $null })
    }
}
$order = @{}; for ($i = 0; $i -lt $jobs.Count; $i++) { $order[$jobs[$i].Id] = $i }
$report = @($report | Sort-Object { $order[$_.id] })
$allOk = -not ($report | Where-Object { -not $_.ok })
[Console]::Out.WriteLine(([ordered]@{ ok = [bool]$allOk; maxParallel = $parallel; durationMs = $sw.ElapsedMilliseconds; jobs = $report } | ConvertTo-Json -Compress -Depth 8))
exit $(if ($allOk) { 0 } else { 1 })
