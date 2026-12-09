# Automated test of ai/tools/Invoke-JiraOrchestrator.ps1 using deterministic stubs (no real AI, no network).
# Run with: pwsh -NoProfile -File ai/tools/tests/Test-JiraOrchestrator.ps1
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\git\lib\GitGateway.ps1')

$jiraOrch = (Resolve-Path (Join-Path $PSScriptRoot '..\Invoke-JiraOrchestrator.ps1')).Path
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
$projCfg = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $repoRoot 'ai\project.json') | ConvertFrom-Json
$testRepo = [string]$projCfg.repos[0]
$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('jira-orch-test-' + [guid]::NewGuid().ToString('N'))
$wtParent = Join-Path $tempRoot "wt-$testRepo"
$wtPath = Join-Path $wtParent 'abc-123-demo'
$auditDir = Join-Path $tempRoot 'audit'
$runsDir = Join-Path $tempRoot 'runs'
$branch = 'tmp-jira-orch-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
$wtCreated = $false
$failures = 0

$oldAuditDir = $env:AI_SHELL_AUDIT_DIR
$oldRunsDir = $env:AI_RUNS_DIR
$oldDepth = $env:AI_CALL_DEPTH
$oldCaller = $env:AI_CALLER

New-Item -ItemType Directory -Force -Path $wtParent, $auditDir, $runsDir | Out-Null

function Check([string]$Name, [bool]$Ok, $Detail = '') {
    if ($Ok) { Write-Host "PASS  $Name" }
    else { Write-Host "FAIL  $Name  $Detail"; $script:failures++ }
}

$stubAsk = Join-Path $tempRoot 'stub-ask.ps1'
Set-Content -LiteralPath $stubAsk -Encoding UTF8 -Value @'
param(
    [string]$Target, [string]$PromptFile, [string]$WorkDir, [int]$TimeoutSec = 120,
    [string]$Model, [string]$Effort, [string]$RegistryPath, [string]$LocalRegistryPath, [string]$LiveLogFile
)
$prompt = Get-Content -Raw -Encoding UTF8 -LiteralPath $PromptFile
$reply = if ($prompt -match 'Step 1 of 4') {
    "1. Files to modify: demo.cs`n2. Step-by-step plan: apply fix`n3. Done criteria: clean diff"
} else {
    "VERDICT: ACCEPT`nAll Jira criteria verified."
}
[Console]::Out.WriteLine(([ordered]@{ ok = $true; target = $Target; durationMs = 10; summary = $reply; truncated = $false; error = $null; verified = $true } | ConvertTo-Json -Compress))
exit 0
'@

$stubWorker = Join-Path $tempRoot 'stub-worker.ps1'
Set-Content -LiteralPath $stubWorker -Encoding UTF8 -Value @'
param(
    [string]$Target, [string]$Worktree, [string]$PromptFile, [int]$TimeoutSec = 1800,
    [string]$Tier, [string]$Model, [string]$Effort, [string]$LocalRegistryPath, [string]$LiveLogFile, [switch]$DryRun
)
$lastFile = Join-Path $Worktree ".ai-worker-$Target-last.md"
Set-Content -LiteralPath $lastFile -Value 'Implemented plan cleanly.' -Encoding UTF8
[Console]::Out.WriteLine(([ordered]@{ ok = $true; target = $Target; exitCode = 0; durationMs = 12; lastMessageFile = $lastFile; diffStat = '1 file changed'; error = $null } | ConvertTo-Json -Compress))
exit 0
'@

function Invoke-JiraOrch([string[]]$ExtraArgs) {
    $env:AI_SHELL_AUDIT_DIR = $auditDir
    $env:AI_RUNS_DIR = $runsDir
    $env:AI_CALLER = 'test-jira-orch'
    Remove-Item Env:\AI_CALL_DEPTH -ErrorAction SilentlyContinue
    $lines = @(& pwsh -NoProfile -File $jiraOrch @ExtraArgs 2>&1)
    $exit = $LASTEXITCODE
    $jsonLine = $lines | Where-Object { "$($_)".TrimStart().StartsWith('{') } | Select-Object -Last 1
    $parsed = $null
    if ($jsonLine) { try { $parsed = "$jsonLine" | ConvertFrom-Json } catch { } }
    return [pscustomobject]@{ Exit = $exit; Json = $parsed; Raw = (($lines | ForEach-Object { "$_" }) -join "`n") }
}

try {
    Invoke-GatedGit -Root $repoRoot -GitArgs 'worktree', 'add', $wtPath, '-b', $branch 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not create temp worktree (exit $LASTEXITCODE)" }
    $wtCreated = $true

    # 1. Rejects unknown repo.
    $r = Invoke-JiraOrch @('-Key', 'ABC-123', '-Repo', 'NoSuchRepo', '-Worktree', $wtPath, '-Summary', 'Demo', '-DryRun')
    Check 'unknown repo rejected' ($r.Exit -eq 1 -and $r.Json.status -eq 'invalid-args') $r.Raw

    # 2. Rejects combining -UseFastBuild and -VerifyCommand.
    $r = Invoke-JiraOrch @('-Key', 'ABC-123', '-Repo', $testRepo, '-Worktree', $wtPath, '-Summary', 'Demo', '-UseFastBuild', '-VerifyCommand', 'echo hi', '-DryRun')
    Check 'combining -UseFastBuild and -VerifyCommand rejected' ($r.Exit -eq 1 -and $r.Json.status -eq 'invalid-args') $r.Raw

    # 3. DryRun with -UseFastBuild wires Deliver-JiraTask.ps1 -NoPush and masks secrets in task.md.
    $r = Invoke-JiraOrch @('-Key', 'ABC-123', '-Repo', $testRepo, '-Worktree', $wtPath, '-Summary', 'Fix filter with token api_key=sk-1234567890abcdef1234567890', '-Profile', 'claude-codex', '-UseFastBuild', '-TestProjects', 'tests/a.csproj', '-DryRun')
    $taskText = if ($r.Json -and $r.Json.taskFile -and (Test-Path -LiteralPath $r.Json.taskFile)) { Get-Content -Raw -LiteralPath $r.Json.taskFile } else { '' }
    Check 'dry run wires fast-build verify command, resolves logFile, and masks secrets in brief' (
        $r.Exit -eq 0 -and $r.Json.ok -eq $true -and $r.Json.verifyMode -eq 'fast-build' -and
        $r.Json.verifyCommand -match 'Deliver-JiraTask\.ps1' -and $r.Json.verifyCommand -match '-NoPush' -and
        $r.Json.verifyCommand -match 'tests/a\.csproj' -and $r.Json.logFile -match 'abc-123[\\/]log\.md$' -and
        $taskText -match 'Jira Task: ABC-123' -and $taskText -notmatch 'sk-1234567890abcdef1234567890'
    ) $r.Raw

    # 4. Two-phase flow: -StopAfterPlan returns plan-ready + resumeCommand + delegatedLogBlock.
    $p1 = Invoke-JiraOrch @('-Key', 'ABC-123', '-Repo', $testRepo, '-Worktree', $wtPath, '-Summary', 'Fix edge case', '-Profile', 'claude-codex', '-StopAfterPlan', '-AskScript', $stubAsk, '-WorkerScript', $stubWorker)
    Check 'phase 1 (-StopAfterPlan) returns plan-ready, planFile, resumeCommand, and delegatedLogBlock' (
        $p1.Exit -eq 0 -and $p1.Json.ok -eq $true -and $p1.Json.status -eq 'plan-ready' -and
        $p1.Json.planFile -and (Test-Path -LiteralPath $p1.Json.planFile -PathType Leaf) -and
        $p1.Json.resumeCommand -match '-PlanFile' -and
        $p1.Json.delegatedLogBlock -match 'Delegated: orchestrator \(claude-codex:' -and
        $p1.Json.delegatedLogBlock -match 'plan-ready'
    ) $p1.Raw

    # 5. Phase 2: resume with -PlanFile completes and produces accepted delegatedLogBlock.
    $p2 = Invoke-JiraOrch @('-Key', 'ABC-123', '-Repo', $testRepo, '-Worktree', $wtPath, '-Summary', 'Fix edge case', '-Profile', 'claude-codex', '-PlanFile', $p1.Json.planFile, '-AskScript', $stubAsk, '-WorkerScript', $stubWorker)
    Check 'phase 2 (-PlanFile) completes with accepted status and delegatedLogBlock' (
        $p2.Exit -eq 0 -and $p2.Json.ok -eq $true -and $p2.Json.status -eq 'accepted' -and
        $p2.Json.planFile -and $p2.Json.diffStat -ne $null -and $p2.Json.cliStartCount -ge 1 -and
        $p2.Json.resultFile -and (Test-Path -LiteralPath $p2.Json.resultFile -PathType Leaf)
    ) $p2.Raw
    $p2Full = Get-Content -Raw -Encoding UTF8 -LiteralPath $p2.Json.resultFile | ConvertFrom-Json
    Check 'default output stays under 2000 characters; full result keeps steps and delegated log block' (
        $p2.Raw.Length -lt 2000 -and $p2Full.steps.Count -gt 0 -and
        $p2Full.delegatedLogBlock -match 'Verdict: accepted' -and $p2Full.acceptanceCycles -eq 1
    ) "chars=$($p2.Raw.Length); result=$($p2.Json.resultFile)"
}
finally {
    if ($null -eq $oldAuditDir) { Remove-Item Env:\AI_SHELL_AUDIT_DIR -ErrorAction SilentlyContinue } else { $env:AI_SHELL_AUDIT_DIR = $oldAuditDir }
    if ($null -eq $oldRunsDir) { Remove-Item Env:\AI_RUNS_DIR -ErrorAction SilentlyContinue } else { $env:AI_RUNS_DIR = $oldRunsDir }
    if ($null -eq $oldDepth) { Remove-Item Env:\AI_CALL_DEPTH -ErrorAction SilentlyContinue } else { $env:AI_CALL_DEPTH = $oldDepth }
    if ($null -eq $oldCaller) { Remove-Item Env:\AI_CALLER -ErrorAction SilentlyContinue } else { $env:AI_CALLER = $oldCaller }
    if ($wtCreated -and (Test-Path -LiteralPath $wtPath)) {
        Get-ChildItem -LiteralPath $wtPath -Force -Filter '.ai-worker-*-last.md' -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
        Invoke-GatedGit -Root $repoRoot -GitArgs 'worktree', 'remove', $wtPath 2>&1 | Out-Null
        Invoke-GatedGit -Root $repoRoot -GitArgs 'branch', '-d', $branch 2>&1 | Out-Null
    }
    Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failures -gt 0) { Write-Host "$failures check(s) FAILED"; exit 1 }
Write-Host 'All checks passed'
