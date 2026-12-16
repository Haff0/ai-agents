# Runs benchmark cases (past tasks with a known good commit) against harness variants with `claude -p` and records
# cost, time, turns and how close the result is to the real commit. Calls another Claude process: run it only when
# the user asked for a benchmark run.
#
#   pwsh -NoProfile -File ai/tools/bench/Invoke-HarnessBench.ps1 -Cases ai-project/bench/cases/*.json -Variants current,before-trim [-MaxTurns 60] [-MaxBudgetUsd 3] [-TimeoutSec 1800] [-SetupOnly]
#
# Each case x variant gets its own folder <workspace>/worktree/bench/<run>/<case>-<variant>: a copy of the harness
# snapshot (with its own empty Git repo, so nothing reaches the root repo), a junction src -> <workspace>/src, and a
# detached worktree of the case repo at the base commit. Results: %LOCALAPPDATA%/AiKit/bench/results/<run>/.
# -SetupOnly builds the folders, writes the prompt and stops before calling Claude (checks the setup for free).

param(
    [Parameter(Mandatory)][string[]]$Cases,
    [Parameter(Mandatory)][string[]]$Variants,
    [int]$MaxTurns = 60,
    [double]$MaxBudgetUsd = 3,
    [int]$TimeoutSec = 1800,
    [string]$Model,
    [ValidateSet('', 'low', 'medium', 'high', 'xhigh', 'max')][string]$Effort = '',
    [ValidateSet('acceptEdits', 'default', 'plan')][string]$PermissionMode = 'acceptEdits',
    [string]$RunId = (Get-Date -Format 'yyyyMMdd-HHmmss'),
    [switch]$SetupOnly,
    [switch]$Keep
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BenchCommon.ps1')

$ws = Get-BenchWorkspace
$resultsDir = Join-Path (Get-BenchHome) "results/$RunId"
New-Item -ItemType Directory -Force $resultsDir | Out-Null

$promptRules = @'
This is a benchmark run of a past task. The ticket text below is complete: do not fetch Jira or change it.
The code worktree already exists at {0} (detached at the base commit): change code only there and create no other worktree.
Do not build, run tests, commit, push or open a PR; verify by reading. Finish with a short report: what changed, what is unverified.

Task {1} (repo {2}):
{3}
'@

function New-RunFolder {
    param($Case, [string]$Variant)
    return New-BenchRunFolder (Join-Path $ws "worktree/bench/$RunId/$($Case.id)-$Variant") $Variant
}

function New-CaseWorktree {
    param($Case, [string]$RunDir)
    $repoDir = Join-Path $ws "src/$($Case.repo)"
    $wt = Join-Path $RunDir "worktree/wt-$($Case.repo)/bench-$($Case.id)"
    $git = Invoke-BenchGit $repoDir @('worktree', 'add', '--detach', $wt, $Case.base)
    if ($git.code -ne 0) { throw "worktree add failed: $($git.out)" }
    return $wt
}

function Invoke-Claude {
    param([string]$RunDir, [string]$PromptFile, [string]$OutFile)
    $options = @{ MaxBudgetUsd = $MaxBudgetUsd; PermissionMode = $PermissionMode; Model = $Model; Effort = $Effort; MaxTurns = $MaxTurns; TimeoutSec = $TimeoutSec }
    return Invoke-BenchClaude $RunDir $PromptFile $OutFile $options
}

function Get-ChangedFiles {
    param([string]$Wt)
    $status = Invoke-BenchGit $Wt @('status', '--porcelain=v1', '-uall')
    return @($status.out -split "`n" | Where-Object { $_.Length -gt 3 } | ForEach-Object { ($_.Substring(3) -split ' -> ')[-1].Trim('"') })
}

function Save-Diffs {
    param($Case, [string]$Wt, [string]$OutDir)
    $repoDir = Join-Path $ws "src/$($Case.repo)"
    $ref = Invoke-BenchGit $repoDir @('diff', $Case.base, $Case.reference)
    Set-Content (Join-Path $OutDir 'reference.diff') $ref.out -Encoding utf8
    $refFiles = (Invoke-BenchGit $repoDir @('diff', '--name-only', $Case.base, $Case.reference)).out -split "`n" | Where-Object { $_ }
    $candFiles = Get-ChangedFiles $Wt
    $cand = (Invoke-BenchGit $Wt @('diff', 'HEAD')).out
    foreach ($f in $candFiles) {
        $full = Join-Path $Wt $f
        if ((Invoke-BenchGit $Wt @('ls-files', '--error-unmatch', $f)).code -ne 0 -and (Test-Path $full -PathType Leaf)) {
            $body = (@(Get-Content $full) | ForEach-Object { "+$_" }) -join "`n"
            $cand += "`n+++ new file $f`n$body"
        }
    }
    Set-Content (Join-Path $OutDir 'candidate.diff') $cand -Encoding utf8
    return @{ referenceFiles = @($refFiles); candidateFiles = @($candFiles); candidateDiff = $cand }
}

function Get-Score {
    param($Case, $Diffs)
    $ref = @($Diffs.referenceFiles); $cand = @($Diffs.candidateFiles)
    $hit = @($cand | Where-Object { $ref -contains $_ }).Count
    $added = (($Diffs.candidateDiff -split "`n") | Where-Object { $_ -match '^\+' }) -join "`n"
    $checks = @($Case.mustContain | Where-Object { $_ } | ForEach-Object { [pscustomobject]@{ pattern = $_; found = [bool]($added -match $_) } })
    return [ordered]@{
        fileRecall    = if ($ref.Count) { [math]::Round($hit / $ref.Count, 2) } else { $null }
        filePrecision = if ($cand.Count) { [math]::Round($hit / $cand.Count, 2) } else { 0 }
        mustContain   = "$(@($checks | Where-Object found).Count)/$($checks.Count)"
        missing       = @($checks | Where-Object { -not $_.found } | ForEach-Object pattern)
    }
}

function Remove-CaseWorktree {
    param($Case, [string]$Wt)
    $repoDir = Join-Path $ws "src/$($Case.repo)"
    if ((Invoke-BenchGit $repoDir @('worktree', 'remove', '--force', $Wt)).code -ne 0) {
        Remove-Item $Wt -Recurse -Force -ErrorAction SilentlyContinue   # diffs are saved; the gateway refuses --force on a dirty tree
        Invoke-BenchGit $repoDir @('worktree', 'prune') | Out-Null
    }
}

function Invoke-OneRun {
    param($Case, [string]$Variant)
    $outDir = Join-Path $resultsDir "$($Case.id)-$Variant"
    New-Item -ItemType Directory -Force $outDir | Out-Null
    $runDir = New-RunFolder $Case $Variant
    $wt = New-CaseWorktree $Case $runDir
    $promptFile = Join-Path $outDir 'prompt.md'
    Set-Content $promptFile ($promptRules -f $wt, $Case.id, $Case.repo, $Case.prompt) -Encoding utf8
    $result = [ordered]@{ case = $Case.id; variant = $Variant; size = $Case.size; runDir = $runDir; worktree = $wt }
    if ($SetupOnly) { $result.setupOnly = $true; return $result }
    $proc = Invoke-Claude $runDir $promptFile (Join-Path $outDir 'claude.json')
    $result.process = $proc
    $result.usage = Get-BenchUsage (Join-Path $outDir 'claude.json')
    $result.score = Get-Score $Case (Save-Diffs $Case $wt $outDir)
    if (-not $Keep) { Remove-CaseWorktree $Case $wt; Remove-Item $runDir -Recurse -Force -ErrorAction SilentlyContinue }
    return $result
}

$caseFiles = @($Cases | ForEach-Object { Get-ChildItem $_ -File -ErrorAction SilentlyContinue } | Sort-Object FullName -Unique)
if (-not $caseFiles.Count) { Write-BenchJson @{ ok = $false; error = 'no case files matched' }; exit 1 }
$all = @()
foreach ($file in $caseFiles) {
    $case = Read-BenchCase $file.FullName
    foreach ($variant in $Variants) {
        try { $r = Invoke-OneRun $case $variant }
        catch { $r = [ordered]@{ case = $case.id; variant = $variant; error = "$_" } }
        $outDir = Join-Path $resultsDir "$($case.id)-$variant"
        New-Item -ItemType Directory -Force $outDir | Out-Null
        $r | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $outDir 'result.json') -Encoding utf8
        $all += $r
    }
}
$failed = @($all | Where-Object { $_.error }).Count
Write-BenchJson @{ ok = ($failed -eq 0); run = $RunId; results = $resultsDir; runs = $all.Count; failed = $failed }
if ($failed) { exit 1 }
