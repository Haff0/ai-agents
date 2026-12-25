# Automated test of ai/tools/Invoke-AiOrchestrator.ps1 (4-step Planner <-> Executor loop) using deterministic stubs.
# Calls no real AI CLI and makes no network requests. Writes only under the system temp directory.
# Run with: pwsh -NoProfile -File ai/tools/tests/Test-AiOrchestrator.ps1
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\git\lib\GitGateway.ps1')

$orchScript = (Resolve-Path (Join-Path $PSScriptRoot '..\Invoke-AiOrchestrator.ps1')).Path
$workerScript = (Resolve-Path (Join-Path $PSScriptRoot '..\Invoke-AiWorker.ps1')).Path
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('orch-test-' + [guid]::NewGuid().ToString('N'))
$wtParent = Join-Path $tempRoot 'wt-Repo'
$wtPath = Join-Path $wtParent 'task-slug'
$auditDir = Join-Path $tempRoot 'audit'
$runsDir = Join-Path $tempRoot 'runs'
$branch = 'tmp-orch-test-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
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
$stateFile = $env:ORCH_STUB_STATE
$prompt = Get-Content -Raw -Encoding UTF8 -LiteralPath $PromptFile
$isHelper = ($prompt -match 'Step 1a')

# Record helper calls to per-call marker files so parallel helper runs never race on state.json.
if ($isHelper) {
    $markerDir = Split-Path -Parent $stateFile
    $markerPath = Join-Path $markerDir ("helper-call-$Target-" + [guid]::NewGuid().ToString('N').Substring(0,6) + '.txt')
    Set-Content -LiteralPath $markerPath -Value "$Target|$Model|$Effort" -Encoding UTF8
    if ($env:ORCH_HELPER_FAIL_TARGET -and $Target -eq $env:ORCH_HELPER_FAIL_TARGET) {
        [Console]::Out.WriteLine(([ordered]@{ ok = $false; target = $Target; durationMs = 5; summary = 'quota exhausted'; truncated = $false; error = 'exit-1'; verified = $true } | ConvertTo-Json -Compress))
        exit 1
    }
    $hReply = "- Found target symbol in src/Demo.cs:42 (reported by $Target)"
    [Console]::Out.WriteLine(([ordered]@{ ok = $true; target = $Target; durationMs = 8; summary = $hReply; truncated = $false; error = $null; verified = $true } | ConvertTo-Json -Compress))
    exit 0
}

$state = Get-Content -Raw -LiteralPath $stateFile | ConvertFrom-Json
$call = [int]$state.plannerCalls + 1
$state.plannerCalls = $call
$state.plannerArgs += "$Target|$Model|$Effort"
$mode = [string]$state.scenario
$reply = ''
if ($prompt -match 'Step 1 of 4') {
    $state.sawHelpers = ($prompt -match 'src/Demo\.cs:42')
    $reply = "1. Files to modify: demo.txt`n2. Step-by-step plan: write v1`n3. Done criteria: verify passes"
}
elseif ($prompt -match 'Step 3 of 4') {
    $state.replanPromptLen = [Math]::Max([int]$state.replanPromptLen, $prompt.Length)
    if ($prompt -match 'AlphaTest') { $state.replanSawFailName = $true }
    if ($prompt -match 'noise line 100 ') { $state.replanSawNoise = $true }
    if ($mode -eq 'handoff-blocked') { $reply = "VERDICT: BLOCKED`nNeed user decision on missing endpoint." }
    else { $reply = "VERDICT: REPLAN`nRoot cause: marker missing.`nRevised plan: set marker to pass." }
}
elseif ($prompt -match 'Step 4 of 4') {
    $acc = [int]$state.acceptCalls + 1
    $state.acceptCalls = $acc
    if ($mode -eq 'revise-then-accept' -and $acc -eq 1) {
        $reply = "VERDICT: REVISE`nAdd missing edge-case check."
    }
    else {
        $reply = "VERDICT: ACCEPT`nAll Done criteria verified."
    }
}
$state | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $stateFile -Encoding UTF8
[Console]::Out.WriteLine(([ordered]@{ ok = $true; target = $Target; durationMs = 10; summary = $reply; truncated = $false; error = $null; verified = $true } | ConvertTo-Json -Compress))
exit 0
'@

$stubWorker = Join-Path $tempRoot 'stub-worker.ps1'
Set-Content -LiteralPath $stubWorker -Encoding UTF8 -Value @'
param(
    [string]$Target, [string]$Worktree, [string]$PromptFile, [int]$TimeoutSec = 1800,
    [string]$Tier, [string]$Model, [string]$Effort, [string]$LocalRegistryPath, [string]$LiveLogFile, [switch]$DryRun
)
$stateFile = $env:ORCH_STUB_STATE
$state = Get-Content -Raw -LiteralPath $stateFile | ConvertFrom-Json
$call = [int]$state.executorCalls + 1
$state.executorCalls = $call
$state.executorArgs += "$Target|$Model|$Effort"
$prompt = Get-Content -Raw -Encoding UTF8 -LiteralPath $PromptFile
$state.execPromptMax = [Math]::Max([int]$state.execPromptMax, $prompt.Length)
if ($call -ge 2 -and $prompt -match 'AlphaTest') { $state.execSawFailName = $true }
if ($prompt -match 'noise line 100 ') { $state.execSawNoise = $true }
$mode = [string]$state.scenario
$lastFile = Join-Path $Worktree ".ai-worker-$Target-last.md"
$markerFile = Join-Path $Worktree '.orch-verify-state'
$reply = "Applied edits on attempt $call."

if ($mode -eq 'happy' -or $mode -eq 'revise-then-accept') {
    Set-Content -LiteralPath $markerFile -Value 'PASS' -Encoding UTF8
}
elseif ($mode -eq 'replan-recover') {
    if ($prompt -match 'Revised plan: set marker to pass') {
        Set-Content -LiteralPath $markerFile -Value 'PASS' -Encoding UTF8
        $reply = 'Applied revised plan.'
    }
    else {
        Set-Content -LiteralPath $markerFile -Value 'FAIL' -Encoding UTF8
        $reply = 'First plan attempt.'
    }
}
elseif ($mode -eq 'handoff-blocked') {
    $reply = "Checked codebase.`nORCHESTRATOR_HANDOFF: Required API contract does not exist."
}
elseif ($mode -eq 'replan-exhausted') {
    Set-Content -LiteralPath $markerFile -Value 'FAIL' -Encoding UTF8
    $reply = 'Still failing.'
}

Set-Content -LiteralPath $lastFile -Value $reply -Encoding UTF8
$state | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $stateFile -Encoding UTF8
[Console]::Out.WriteLine(([ordered]@{ ok = $true; target = $Target; exitCode = 0; durationMs = 15; lastMessageFile = $lastFile; diffStat = '1 file changed'; error = $null } | ConvertTo-Json -Compress))
exit 0
'@

function New-ScenarioState([string]$Scenario) {
    $dir = Join-Path $tempRoot ("run-$Scenario-" + [guid]::NewGuid().ToString('N').Substring(0,6))
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $path = Join-Path $dir 'state.json'
    [ordered]@{ scenario = $Scenario; plannerCalls = 0; executorCalls = 0; acceptCalls = 0; sawHelpers = $false; plannerArgs = @(); executorArgs = @()
        execPromptMax = 0; execSawFailName = $false; execSawNoise = $false; replanPromptLen = 0; replanSawFailName = $false; replanSawNoise = $false } |
        ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $path -Encoding UTF8
    return $path
}

function Invoke-Orch([string[]]$ExtraArgs, [string]$StatePath = $null) {
    $env:AI_SHELL_AUDIT_DIR = $auditDir
    $env:AI_RUNS_DIR = $runsDir
    $env:AI_CALLER = 'test-orch'
    Remove-Item Env:\AI_CALL_DEPTH -ErrorAction SilentlyContinue
    if ($StatePath) { $env:ORCH_STUB_STATE = $StatePath } else { Remove-Item Env:\ORCH_STUB_STATE -ErrorAction SilentlyContinue }
    $lines = @(& pwsh -NoProfile -File $orchScript @ExtraArgs 2>&1)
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

    $taskFile = Join-Path $tempRoot 'task.md'
    Set-Content -LiteralPath $taskFile -Value "Implement feature X safely. Marker SECRET-ORCH-99999 must not enter audit." -Encoding UTF8
    $verifyCmd = 'if ((Test-Path .orch-verify-state) -and ((Get-Content -Raw .orch-verify-state).Trim() -eq "PASS")) { "tests ok"; exit 0 } else { "test failed"; exit 1 }'

    # 1. Verify no -Effort override parameter exists (thinking/effort locked by profile).
    $cmdInfo = Get-Command $orchScript
    Check 'Invoke-AiOrchestrator exposes no -Effort override parameter' (-not $cmdInfo.Parameters.ContainsKey('Effort'))

    # 2. DryRun built-in profile.
    $r = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'claude-codex', '-DryRun')
    Check 'dry run resolves built-in profile with locked efforts' (
        $r.Exit -eq 0 -and $r.Json.dryRun -eq $true -and $r.Json.effortLocked -eq $true -and
        $r.Json.planner.target -eq 'claude' -and $r.Json.planner.effort -eq 'medium' -and
        $r.Json.executor.target -eq 'codex' -and $r.Json.executor.effort -eq 'low'
    ) $r.Raw

    # 3. Unknown profile rejected.
    # Plan 082: profiles without Claude (vibe worker, script-patch executor on the gateway).
    $r = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'codex-patch', '-DryRun')
    Check 'dry run resolves the script-patch executor of codex-patch' (
        $r.Exit -eq 0 -and $r.Json.executor.mode -eq 'script-patch' -and $r.Json.executor.combo -eq 'codex-pool'
    ) $r.Raw
    $r = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'codex-vibe', '-DryRun')
    Check 'dry run resolves the vibe worker executor of codex-vibe' (
        $r.Exit -eq 0 -and $r.Json.executor.target -eq 'vibe' -and $r.Json.executor.mode -eq 'worker'
    ) $r.Raw

    $r = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'does-not-exist', '-DryRun')
    Check 'unknown profile rejected with invalid-profile status' ($r.Exit -eq 1 -and $r.Json.status -eq 'invalid-profile') $r.Raw

    # 4. Custom overlay profile in registry.local.json + agy worker DryRun.
    $localOverlay = Join-Path $tempRoot 'registry.local.json'
    [ordered]@{
        version = 1
        targets = @{}
        orchestratorProfiles = [ordered]@{
            'custom-neon' = [ordered]@{
                description = 'Custom machine profile'
                planner     = [ordered]@{ target = 'agy'; model = 'gemini-4-neon'; effort = 'high' }
                executor    = [ordered]@{ target = 'agy'; model = 'gemini-4-hydrogen'; effort = 'low' }
                limits      = [ordered]@{ executorFailuresBeforeReplan = 2; maxReplanCycles = 1; maxAcceptanceRetries = 1 }
            }
        }
    } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $localOverlay -Encoding UTF8
    $r = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'custom-neon', '-LocalRegistryPath', $localOverlay, '-DryRun')
    Check 'local registry overlay adds custom orchestrator profile' (
        $r.Exit -eq 0 -and $r.Json.profile -eq 'custom-neon' -and
        $r.Json.planner.model -eq 'gemini-4-neon' -and $r.Json.executor.model -eq 'gemini-4-hydrogen' -and
        $r.Json.limits.maxReplanCycles -eq 1
    ) $r.Raw

    $agyDry = & pwsh -NoProfile -File $workerScript -Target agy -Worktree $wtPath -PromptFile $taskFile -Model 'gemini-4-hydrogen' -Effort low -DryRun | ConvertFrom-Json
    Check 'Invoke-AiWorker supports agy target with locked model and effort' (
        $agyDry.dryRun -eq $true -and $agyDry.command -eq 'agy' -and $agyDry.effort -eq 'low' -and
        ($agyDry.args -contains '--mode') -and ($agyDry.args -contains 'accept-edits') -and
        ($agyDry.args -contains '--effort') -and ($agyDry.args -contains '--model')
    ) ($agyDry | ConvertTo-Json -Compress)

    # 5. Nesting guard.
    $env:AI_CALL_DEPTH = '1'
    $nestedRaw = @(& pwsh -NoProfile -File $orchScript -Worktree $wtPath -TaskFile $taskFile -DryRun 2>&1)
    $nestedExit = $LASTEXITCODE
    $nestedJson = ($nestedRaw | Where-Object { "$($_)".TrimStart().StartsWith('{') } | Select-Object -Last 1) | ConvertFrom-Json
    Remove-Item Env:\AI_CALL_DEPTH -ErrorAction SilentlyContinue
    Check 'nested call refused when AI_CALL_DEPTH=1' ($nestedExit -eq 1 -and $nestedJson.status -eq 'refused' -and $nestedJson.error -match 'nested') ($nestedRaw -join "`n")

    # 6. Main checkout refused.
    $r = Invoke-Orch @('-Worktree', $repoRoot, '-TaskFile', $taskFile, '-DryRun')
    Check 'main checkout / main branch refused' ($r.Exit -eq 1 -and $r.Json.status -eq 'refused') $r.Raw

    # 7. Happy path: Plan -> Execute -> Verify -> Accept.
    $st = New-ScenarioState 'happy'
    $r = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'claude-codex', '-VerifyCommand', $verifyCmd, '-AskScript', $stubAsk, '-WorkerScript', $stubWorker, '-Acceptance', 'always', '-Helpers', 'always') $st
    $stData = Get-Content -Raw -LiteralPath $st | ConvertFrom-Json
    Check 'happy path completes all 4 steps and passes locked model/effort' (
        $r.Exit -eq 0 -and $r.Json.ok -eq $true -and $r.Json.status -eq 'accepted' -and
        $r.Json.replanCycles -eq 0 -and $r.Json.acceptanceCycles -eq 1 -and
        $stData.plannerCalls -eq 2 -and $stData.executorCalls -eq 1 -and
        $stData.plannerArgs[0] -eq 'claude|opus|medium' -and $stData.executorArgs[0] -eq 'codex|gpt-6-luna|low'
    ) $r.Raw

    # 8. 2 consecutive verify failures -> Re-plan -> Recover -> Accept.
    $st = New-ScenarioState 'replan-recover'
    $r = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'claude-codex', '-VerifyCommand', $verifyCmd, '-AskScript', $stubAsk, '-WorkerScript', $stubWorker, '-Acceptance', 'always', '-Helpers', 'always') $st
    $stData = Get-Content -Raw -LiteralPath $st | ConvertFrom-Json
    Check 'two consecutive verify failures trigger Planner re-plan then recover' (
        $r.Exit -eq 0 -and $r.Json.ok -eq $true -and $r.Json.status -eq 'accepted' -and
        $r.Json.replanCycles -eq 1 -and $stData.executorCalls -eq 3 -and $stData.plannerCalls -eq 3
    ) $r.Raw

    # 9. Immediate ORCHESTRATOR_HANDOFF -> Planner BLOCKED.
    $st = New-ScenarioState 'handoff-blocked'
    $r = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'claude-codex', '-VerifyCommand', $verifyCmd, '-AskScript', $stubAsk, '-WorkerScript', $stubWorker, '-Acceptance', 'always', '-Helpers', 'always') $st
    $stData = Get-Content -Raw -LiteralPath $st | ConvertFrom-Json
    Check 'ORCHESTRATOR_HANDOFF escalates immediately to Planner and stops on BLOCKED' (
        $r.Exit -eq 1 -and $r.Json.ok -eq $false -and $r.Json.status -eq 'blocked' -and
        $r.Json.replanCycles -eq 1 -and $stData.executorCalls -eq 1 -and $stData.plannerCalls -eq 2
    ) $r.Raw

    # 10. Acceptance REVISE -> Executor fix -> Acceptance ACCEPT.
    $st = New-ScenarioState 'revise-then-accept'
    $r = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'claude-codex', '-VerifyCommand', $verifyCmd, '-AskScript', $stubAsk, '-WorkerScript', $stubWorker, '-Acceptance', 'always', '-Helpers', 'always') $st
    $stData = Get-Content -Raw -LiteralPath $st | ConvertFrom-Json
    Check 'acceptance REVISE runs one targeted revision loop then accepts' (
        $r.Exit -eq 0 -and $r.Json.ok -eq $true -and $r.Json.status -eq 'accepted' -and
        $r.Json.acceptanceCycles -eq 2 -and $stData.executorCalls -eq 2
    ) $r.Raw

    # 11. Re-plan cap reached -> escalated.
    $st = New-ScenarioState 'replan-exhausted'
    $r = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'custom-neon', '-LocalRegistryPath', $localOverlay, '-VerifyCommand', $verifyCmd, '-AskScript', $stubAsk, '-WorkerScript', $stubWorker, '-Acceptance', 'always', '-Helpers', 'always') $st
    Check 'exceeding maxReplanCycles stops cleanly with status=escalated' (
        $r.Exit -eq 1 -and $r.Json.ok -eq $false -and $r.Json.status -eq 'escalated' -and $r.Json.replanCycles -eq 1
    ) $r.Raw

    # 12. Audit record written and task text never leaked into audit log.
    $auditFiles = @(Get-ChildItem -LiteralPath $auditDir -Filter '*.jsonl' -ErrorAction SilentlyContinue)
    $auditRaw = ($auditFiles | ForEach-Object { Get-Content -Raw -LiteralPath $_.FullName }) -join "`n"
    Check 'orchestrator-run audit records written without leaking task content' (
        $auditFiles.Count -ge 1 -and $auditRaw -match '"type":"orchestrator-run"' -and $auditRaw -notmatch 'SECRET-ORCH-99999'
    ) $auditRaw

    # 13. -StopAfterPlan stops after Step 1 with plan-ready and zero executor calls.
    $st = New-ScenarioState 'happy'
    $planOnly = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'claude-codex', '-StopAfterPlan', '-AskScript', $stubAsk, '-WorkerScript', $stubWorker, '-Acceptance', 'always', '-Helpers', 'always') $st
    $stData = Get-Content -Raw -LiteralPath $st | ConvertFrom-Json
    Check '-StopAfterPlan runs only Step 1 and returns planFile' (
        $planOnly.Exit -eq 0 -and $planOnly.Json.ok -eq $true -and $planOnly.Json.status -eq 'plan-ready' -and
        $planOnly.Json.planFile -and (Test-Path -LiteralPath $planOnly.Json.planFile -PathType Leaf) -and
        $stData.plannerCalls -eq 1 -and $stData.executorCalls -eq 0
    ) $planOnly.Raw

    # 14. -PlanFile skips Step 1 and runs Steps 2-4 from the approved plan.
    $st = New-ScenarioState 'happy'
    $resumed = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'claude-codex', '-PlanFile', $planOnly.Json.planFile, '-VerifyCommand', $verifyCmd, '-AskScript', $stubAsk, '-WorkerScript', $stubWorker, '-Acceptance', 'always', '-Helpers', 'always') $st
    $stData = Get-Content -Raw -LiteralPath $st | ConvertFrom-Json
    Check '-PlanFile skips Step 1 and completes Steps 2-4 with acceptance' (
        $resumed.Exit -eq 0 -and $resumed.Json.ok -eq $true -and $resumed.Json.status -eq 'accepted' -and
        $stData.plannerCalls -eq 1 -and $stData.executorCalls -eq 1
    ) $resumed.Raw

    # 15. Combining -StopAfterPlan and -PlanFile is rejected.
    $r = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-StopAfterPlan', '-PlanFile', $planOnly.Json.planFile, '-DryRun')
    Check 'combining -StopAfterPlan and -PlanFile is rejected' ($r.Exit -eq 1 -and $r.Json.status -eq 'invalid-args') $r.Raw

    # 16. Profile with plannerHelpers runs parallel read-only helpers and feeds notes to Planner.
    $helperOverlay = Join-Path $tempRoot 'registry.helpers.json'
    [ordered]@{
        version = 1
        targets = @{}
        orchestratorProfiles = [ordered]@{
            'carbon-with-helpers' = [ordered]@{
                description    = 'Carbon planner with two read-only codex helpers'
                planner        = [ordered]@{ target = 'agy'; model = 'gemini-4-carbon-medium'; effort = $null }
                plannerHelpers = @(
                    [ordered]@{ target = 'codex'; model = 'gpt-6-luna'; effort = 'low' },
                    [ordered]@{ target = 'codex-work'; model = 'gpt-6-luna'; effort = 'low' }
                )
                executor       = [ordered]@{ target = 'claude'; model = 'sonnet'; effort = 'low' }
                limits         = [ordered]@{ executorFailuresBeforeReplan = 2; maxReplanCycles = 1; maxAcceptanceRetries = 1; helperTimeoutSec = 60 }
            }
        }
    } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $helperOverlay -Encoding UTF8

    $st = New-ScenarioState 'happy'
    $hr = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'carbon-with-helpers', '-LocalRegistryPath', $helperOverlay, '-VerifyCommand', $verifyCmd, '-AskScript', $stubAsk, '-WorkerScript', $stubWorker, '-Acceptance', 'always', '-Helpers', 'always') $st
    $stData = Get-Content -Raw -LiteralPath $st | ConvertFrom-Json
    $helperSteps = @($hr.Json.steps | Where-Object { $_.phase -eq 'helper-read' })
    Check 'plannerHelpers run in parallel before Step 1 and feed findings into Planner prompt' (
        $hr.Exit -eq 0 -and $hr.Json.ok -eq $true -and $hr.Json.status -eq 'accepted' -and
        $helperSteps.Count -eq 2 -and $helperSteps[0].target -eq 'codex' -and $helperSteps[1].target -eq 'codex-work' -and
        $stData.sawHelpers -eq $true -and $stData.plannerArgs[0] -eq 'agy|gemini-4-carbon-medium|' -and
        $stData.executorArgs[0] -eq 'claude|sonnet|low'
    ) $hr.Raw

    # 17. Single helper failure is non-fatal: Planner still receives surviving helper notes and succeeds.
    $env:ORCH_HELPER_FAIL_TARGET = 'codex-work'
    try {
        $st = New-ScenarioState 'happy'
        $hf = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'carbon-with-helpers', '-LocalRegistryPath', $helperOverlay, '-VerifyCommand', $verifyCmd, '-AskScript', $stubAsk, '-WorkerScript', $stubWorker, '-Acceptance', 'always', '-Helpers', 'always') $st
        $stData = Get-Content -Raw -LiteralPath $st | ConvertFrom-Json
        $hSteps = @($hf.Json.steps | Where-Object { $_.phase -eq 'helper-read' })
        Check 'single helper failure is non-fatal and Planner still receives surviving helper findings' (
            $hf.Exit -eq 0 -and $hf.Json.ok -eq $true -and $hSteps.Count -eq 2 -and
            $hSteps[0].ok -eq $true -and $hSteps[1].ok -eq $false -and $stData.sawHelpers -eq $true
        ) $hf.Raw
    }
    finally { Remove-Item Env:\ORCH_HELPER_FAIL_TARGET -ErrorAction SilentlyContinue }

    # 18. Token diet defaults: small task + passing verify + tiny diff -> 2 CLI launches (plan, executor), helpers and acceptance skipped.
    $st = New-ScenarioState 'happy'
    $sm = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'carbon-with-helpers', '-LocalRegistryPath', $helperOverlay, '-VerifyCommand', $verifyCmd, '-AskScript', $stubAsk, '-WorkerScript', $stubWorker) $st
    $stData = Get-Content -Raw -LiteralPath $st | ConvertFrom-Json
    $markers = @(Get-ChildItem -LiteralPath (Split-Path -Parent $st) -Filter 'helper-call-*.txt' -ErrorAction SilentlyContinue)
    Check 'small task with passing verify and tiny diff runs only plan and executor (helpers and acceptance skipped)' (
        $sm.Exit -eq 0 -and $sm.Json.status -eq 'accepted' -and $sm.Json.acceptanceCycles -eq 0 -and
        $stData.plannerCalls -eq 1 -and $stData.executorCalls -eq 1 -and $markers.Count -eq 0 -and
        (@($sm.Json.skipped) -contains 'helpers') -and (@($sm.Json.skipped) -contains 'acceptance') -and
        @($sm.Json.steps | Where-Object { $_.phase -eq 'helper-read' }).Count -eq 0
    ) $sm.Raw

    # 19. Without a verify command acceptance is never skipped (nothing proved the change works).
    $st = New-ScenarioState 'happy'
    $nv = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'claude-codex', '-AskScript', $stubAsk, '-WorkerScript', $stubWorker) $st
    $stData = Get-Content -Raw -LiteralPath $st | ConvertFrom-Json
    Check 'acceptance=auto still runs when no verify command is configured' ($nv.Exit -eq 0 -and $nv.Json.acceptanceCycles -eq 1 -and $stData.plannerCalls -eq 2) $nv.Raw

    # 20. Large diff (more than 3 files) keeps acceptance in auto mode.
    $bigFiles = 1..4 | ForEach-Object { $f = Join-Path $wtPath "orch-extra-$_.txt"; Set-Content -LiteralPath $f -Value 'x' -Encoding UTF8; $f }
    try {
        $st = New-ScenarioState 'happy'
        $bd = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'claude-codex', '-VerifyCommand', $verifyCmd, '-AskScript', $stubAsk, '-WorkerScript', $stubWorker) $st
        $stData = Get-Content -Raw -LiteralPath $st | ConvertFrom-Json
        Check 'acceptance=auto runs when the diff has more than 3 files' ($bd.Exit -eq 0 -and $bd.Json.acceptanceCycles -eq 1 -and $stData.plannerCalls -eq 2 -and @($bd.Json.skipped).Count -eq 0) $bd.Raw
    }
    finally { $bigFiles | Remove-Item -Force -ErrorAction SilentlyContinue }

    # 21. A long brief keeps helpers in auto mode.
    $longTask = Join-Path $tempRoot 'task-long.md'
    Set-Content -LiteralPath $longTask -Encoding UTF8 -Value ('Refactor the booking flow across modules. ' + ('Detail of the change that spans many areas of the code. ' * 20))
    $st = New-ScenarioState 'happy'
    $lg = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $longTask, '-Profile', 'carbon-with-helpers', '-LocalRegistryPath', $helperOverlay, '-VerifyCommand', $verifyCmd, '-AskScript', $stubAsk, '-WorkerScript', $stubWorker) $st
    Check 'long task brief still runs planner helpers in auto mode' (
        $lg.Exit -eq 0 -and @($lg.Json.steps | Where-Object { $_.phase -eq 'helper-read' }).Count -eq 2 -and -not (@($lg.Json.skipped) -contains 'helpers')
    ) $lg.Raw

    # 22. effortByPhase: plan medium, re-plan medium, acceptance high (built-in profile); old profiles keep the planner effort.
    $st = New-ScenarioState 'replan-recover'
    $ef = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'claude-codex', '-VerifyCommand', $verifyCmd, '-AskScript', $stubAsk, '-WorkerScript', $stubWorker, '-Acceptance', 'always') $st
    $stData = Get-Content -Raw -LiteralPath $st | ConvertFrom-Json
    Check 'planner effort follows effortByPhase (plan medium, re-plan medium, acceptance high)' (
        $ef.Exit -eq 0 -and @($stData.plannerArgs).Count -eq 3 -and $stData.plannerArgs[0] -eq 'claude|opus|medium' -and
        $stData.plannerArgs[1] -eq 'claude|opus|medium' -and $stData.plannerArgs[2] -eq 'claude|opus|high'
    ) $ef.Raw
    $st = New-ScenarioState 'replan-recover'
    $oldr = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'custom-neon', '-LocalRegistryPath', $localOverlay, '-VerifyCommand', $verifyCmd, '-AskScript', $stubAsk, '-WorkerScript', $stubWorker, '-Acceptance', 'always') $st
    $stData = Get-Content -Raw -LiteralPath $st | ConvertFrom-Json
    Check 'profile without effortByPhase keeps the planner effort for every phase' (
        $oldr.Exit -eq 0 -and @($stData.plannerArgs).Count -ge 2 -and (@($stData.plannerArgs | Where-Object { $_ -ne 'agy|gemini-4-neon|high' }).Count -eq 0)
    ) $oldr.Raw

    # 23. A 5000-line failing verify log reaches the next prompts as a digest: test name kept, noise dropped, prompts under their caps.
    $bigVerify = '1..5000 | ForEach-Object { "noise line $_ with some filler text" }; "  Failed Demo.Tests.AlphaTest [5 ms]"; "  Error Message:"; "   Boom happened"; "Failed!  - Failed: 1, Passed: 0, Total: 1"; exit 1'
    $st = New-ScenarioState 'bigverify'
    $bv = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'custom-neon', '-LocalRegistryPath', $localOverlay, '-VerifyCommand', $bigVerify, '-AskScript', $stubAsk, '-WorkerScript', $stubWorker) $st
    $stData = Get-Content -Raw -LiteralPath $st | ConvertFrom-Json
    Check 'huge verify log is digested: failed test name kept, noise dropped, prompts under cap' (
        $bv.Json.status -eq 'escalated' -and $stData.execSawFailName -eq $true -and $stData.replanSawFailName -eq $true -and
        $stData.execSawNoise -eq $false -and $stData.replanSawNoise -eq $false -and
        $stData.execPromptMax -gt 0 -and $stData.execPromptMax -lt 10500 -and $stData.replanPromptLen -gt 0 -and $stData.replanPromptLen -lt 6000
    ) "execMax=$($stData.execPromptMax) replanLen=$($stData.replanPromptLen) $($bv.Raw)"

    # 24. Profile and CLI validation of the new fields; DryRun reports them.
    $r = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'claude-codex', '-DryRun')
    Check 'dry run reports effortByPhase, helpers and acceptance modes' (
        $r.Exit -eq 0 -and $r.Json.effortByPhase.plan -eq 'medium' -and $r.Json.effortByPhase.replan -eq 'medium' -and
        $r.Json.effortByPhase.acceptance -eq 'high' -and $r.Json.acceptance -eq 'auto' -and $r.Json.helpers -eq 'auto'
    ) $r.Raw
    $r = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'claude-codex', '-Acceptance', 'always', '-DryRun')
    Check '-Acceptance always overrides the profile in a dry run' ($r.Exit -eq 0 -and $r.Json.acceptance -eq 'always') $r.Raw
    $badOverlay = Join-Path $tempRoot 'registry.bad.json'
    [ordered]@{ version = 1; targets = @{}; orchestratorProfiles = [ordered]@{ 'bad-effort' = [ordered]@{
                planner = [ordered]@{ target = 'claude'; model = 'opus'; effort = 'high' }; executor = [ordered]@{ target = 'codex'; model = 'gpt-6-luna'; effort = 'low' }
                effortByPhase = [ordered]@{ acceptance = 'bogus' } } } } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $badOverlay -Encoding UTF8
    $r = Invoke-Orch @('-Worktree', $wtPath, '-TaskFile', $taskFile, '-Profile', 'bad-effort', '-LocalRegistryPath', $badOverlay, '-DryRun')
    Check 'invalid effortByPhase value is rejected' ($r.Exit -eq 1 -and $r.Json.status -eq 'invalid-profile') $r.Raw
}
finally {
    Remove-Item Env:\ORCH_STUB_STATE -ErrorAction SilentlyContinue
    if ($null -eq $oldAuditDir) { Remove-Item Env:\AI_SHELL_AUDIT_DIR -ErrorAction SilentlyContinue } else { $env:AI_SHELL_AUDIT_DIR = $oldAuditDir }
    if ($null -eq $oldRunsDir) { Remove-Item Env:\AI_RUNS_DIR -ErrorAction SilentlyContinue } else { $env:AI_RUNS_DIR = $oldRunsDir }
    if ($null -eq $oldDepth) { Remove-Item Env:\AI_CALL_DEPTH -ErrorAction SilentlyContinue } else { $env:AI_CALL_DEPTH = $oldDepth }
    if ($null -eq $oldCaller) { Remove-Item Env:\AI_CALLER -ErrorAction SilentlyContinue } else { $env:AI_CALLER = $oldCaller }
    if ($wtCreated -and (Test-Path -LiteralPath $wtPath)) {
        Get-ChildItem -LiteralPath $wtPath -Force -Filter '.ai-worker-*-last.md' -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath (Join-Path $wtPath '.orch-verify-state') -Force -ErrorAction SilentlyContinue
        Invoke-GatedGit -Root $repoRoot -GitArgs 'worktree', 'remove', $wtPath 2>&1 | Out-Null
        Invoke-GatedGit -Root $repoRoot -GitArgs 'branch', '-d', $branch 2>&1 | Out-Null
    }
    Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failures -gt 0) { Write-Host "$failures check(s) FAILED"; exit 1 }
Write-Host 'All checks passed'
