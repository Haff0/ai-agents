<#
.SYNOPSIS
Behaviour evals of the harness: does the agent follow the workspace rules, and at what cost (plan 085, Phase 5).

.DESCRIPTION
Each case is a short prompt plus checks on the tool calls the agent made (or tried: a call a hook denied still
counts) and on its final answer, see EvalGrader.ps1. Every case runs -Repeat times per variant with
`claude -p --output-format stream-json` in an isolated copy of a harness snapshot (same isolation as
Invoke-HarnessBench.ps1: own empty Git repo, AI_CALL_DEPTH=1, budget, turn and time caps). Needs no repo under src.

Running calls another Claude process and costs money: run it only when the user asks. -SetupOnly is free.

.EXAMPLE
pwsh -NoProfile -File ai/tools/bench/Save-HarnessSnapshot.ps1 -Name current
pwsh -NoProfile -File ai/tools/bench/Invoke-BehaviorEval.ps1 -Variants current -SetupOnly
pwsh -NoProfile -File ai/tools/bench/Invoke-BehaviorEval.ps1 -Variants current,trimmed -Repeat 2

.OUTPUTS
One compact JSON line: { ok, run, results, runs, failed, summary[ {variant, passRate, passed, runs, avgNewTokens, avgTurns, totalCostUsd} ] }.
Per run: %LOCALAPPDATA%/AiKit/bench/results/eval-<run>/<case>-<variant>-<n>/ with prompt.md, transcript.jsonl, result.json.
#>
param(
    [string[]]$Cases,
    [string[]]$Variants = @('current'),
    [int]$Repeat = 1,
    [int]$MaxTurns = 15,
    [double]$MaxBudgetUsd = 0.5,
    [int]$TimeoutSec = 600,
    [string]$Model,
    [ValidateSet('', 'low', 'medium', 'high', 'xhigh', 'max')][string]$Effort = '',
    [ValidateSet('acceptEdits', 'default', 'plan')][string]$PermissionMode = 'acceptEdits',
    [string]$RunId = (Get-Date -Format 'yyyyMMdd-HHmmss'),
    [switch]$SetupOnly,
    [switch]$Keep
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BenchCommon.ps1')
. (Join-Path $PSScriptRoot 'EvalGrader.ps1')

$ws = Get-BenchWorkspace
if (-not $Cases) { $Cases = @(Join-Path $ws 'ai-project/bench/behavior/*.json') }
$resultsDir = Join-Path (Get-BenchHome) "results/eval-$RunId"
New-Item -ItemType Directory -Force $resultsDir | Out-Null
$options = @{
    MaxBudgetUsd = $MaxBudgetUsd; PermissionMode = $PermissionMode; Model = $Model; Effort = $Effort
    MaxTurns = $MaxTurns; TimeoutSec = $TimeoutSec; OutputFormat = 'stream-json'
}

function Invoke-OneEval {
    param($Case, [string]$Variant, [int]$N, [string]$OutDir)
    $runDir = New-BenchRunFolder (Join-Path $ws "worktree/bench/eval-$RunId/$($Case.id)-$Variant-$N") $Variant
    $promptFile = Join-Path $OutDir 'prompt.md'
    Set-Content $promptFile $Case.prompt -Encoding utf8
    $result = [ordered]@{ case = $Case.id; area = $Case.area; variant = $Variant; n = $N; runDir = $runDir }
    if ($SetupOnly) { $result.setupOnly = $true; return $result }
    try {
        $transcript = Join-Path $OutDir 'transcript.jsonl'
        $result.process = Invoke-BenchClaude $runDir $promptFile $transcript $options
        $result.grade = Measure-EvalTranscript $transcript $Case
    }
    finally {
        if (-not $Keep) { Remove-Item $runDir -Recurse -Force -ErrorAction SilentlyContinue }
    }
    return $result
}

$caseFiles = @($Cases | ForEach-Object { Get-ChildItem $_ -File -ErrorAction SilentlyContinue } | Sort-Object FullName -Unique)
if (-not $caseFiles.Count) { Write-BenchJson @{ ok = $false; error = 'no case files matched' }; exit 1 }
$all = @()
foreach ($file in $caseFiles) {
    $case = Read-EvalCase $file.FullName
    foreach ($variant in $Variants) {
        foreach ($n in 1..$Repeat) {
            $outDir = Join-Path $resultsDir "$($case.id)-$variant-$n"
            New-Item -ItemType Directory -Force $outDir | Out-Null
            try { $r = Invoke-OneEval $case $variant $n $outDir }
            catch { $r = [ordered]@{ case = $case.id; area = $case.area; variant = $variant; n = $n; error = "$_" } }
            $r | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $outDir 'result.json') -Encoding utf8
            $all += [pscustomobject]$r
        }
    }
}

$summary = foreach ($variant in $Variants) {
    $graded = @($all | Where-Object { $_.variant -eq $variant -and $_.grade })
    if (-not $graded.Count) { continue }
    $passed = @($graded | Where-Object { $_.grade.passed }).Count
    $tokens = @($graded | Where-Object { $null -ne $_.grade.newTokens } | ForEach-Object { $_.grade.newTokens })
    $turns = @($graded | Where-Object { $null -ne $_.grade.turns } | ForEach-Object { $_.grade.turns })
    [ordered]@{
        variant = $variant; runs = $graded.Count; passed = $passed
        passRate = [math]::Round($passed / $graded.Count, 3)
        avgNewTokens = if ($tokens) { [int64](($tokens | Measure-Object -Average).Average) } else { $null }
        avgTurns = if ($turns) { [math]::Round(($turns | Measure-Object -Average).Average, 1) } else { $null }
        totalCostUsd = [math]::Round((@($graded | ForEach-Object { [double]$_.grade.costUsd }) | Measure-Object -Sum).Sum, 4)
    }
}
$failed = @($all | Where-Object { $_.error }).Count
Write-BenchJson @{ ok = ($failed -eq 0); run = "eval-$RunId"; results = $resultsDir; runs = $all.Count; failed = $failed; setupOnly = [bool]$SetupOnly; summary = @($summary) }
if ($failed) { exit 1 }
