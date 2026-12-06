<#
.SYNOPSIS
  Jira-task wrapper for Invoke-AiOrchestrator.ps1: builds a guardrail-complete task brief, optionally wires
  project fast-build verification, runs the 4-step orchestrator (or stops after Step 1 for Proposal approval),
  and returns a ready-to-paste `Delegated:` block for the Jira task log.
.DESCRIPTION
  Stays project-neutral by reading repo list, docs paths and projectSkillsDir from ai/project.json.
  Never writes to the docs folder, never pushes, and never modifies Jira; the main AI still owns Intake,
  final diff inspection, log.md updates and Finish-Task.ps1.
.EXAMPLE
  pwsh -NoProfile -File ai/tools/Invoke-JiraOrchestrator.ps1 -Key ABC-123 -Repo MyRepo -Worktree worktree\wt-MyRepo\abc-123 -Summary "Fix filter" -Profile claude-codex -UseFastBuild -StopAfterPlan
.EXAMPLE
  pwsh -NoProfile -File ai/tools/Invoke-JiraOrchestrator.ps1 -Key ABC-123 -Repo MyRepo -Worktree worktree\wt-MyRepo\abc-123 -Summary "Fix filter" -Profile claude-codex -UseFastBuild -PlanFile C:\Temp\plan-v1.md
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z][A-Za-z0-9]*-\d+$')][string]$Key,
    [Parameter(Mandatory)][string]$Repo,
    [Parameter(Mandatory)][string]$Worktree,
    [string]$BriefFile,
    [string]$Summary,
    [string]$Scope,
    [string]$Profile,
    # Plan 082: passed to Invoke-AiOrchestrator.ps1; 'auto' (profile default) skips helpers for a small brief and the
    # planner acceptance for a small verified change, 'always' keeps both.
    [ValidateSet('auto', 'always')][string]$Acceptance,
    [ValidateSet('auto', 'always')][string]$Helpers,
    [switch]$StopAfterPlan,
    [string]$PlanFile,
    [switch]$UseFastBuild,
    [string[]]$TestProjects,
    [string]$VerifyCommand,
    [switch]$Commit,
    [string]$CommitMessage,
    [string]$ProfilesPath,
    [string]$RegistryPath,
    [string]$LocalRegistryPath,
    [string]$OrchestratorScript,
    [string]$AskScript,
    [string]$WorkerScript,
    [string]$Root,
    [ValidateSet('full')][string]$Detail,
    [switch]$DryRun
)
$ErrorActionPreference = 'Stop'

$script:Utf8 = [Text.UTF8Encoding]::new($false)
. (Join-Path $PSScriptRoot 'lib\Common.ps1')
. (Join-Path $PSScriptRoot '..\hooks\shell-audit-hook.ps1')   # Hide-Secret
. (Join-Path $PSScriptRoot 'git\lib\GitGateway.ps1')          # Invoke-GatedGit
. (Join-Path $PSScriptRoot 'lib\RunState.ps1')

function Stop-Wrapper {
    param([string]$Status, [string]$ErrorText)
    [Console]::Out.WriteLine(([ordered]@{ ok = $false; status = $Status; key = $Key.ToUpperInvariant(); repo = $Repo; error = $ErrorText } | ConvertTo-Json -Compress))
    exit 1
}

function Quote-PsSingle {
    param([string]$Value)
    return "'" + ($Value -replace "'", "''") + "'"
}

function Test-SensitiveFileName {
    param([string]$Path)
    $leaf = [IO.Path]::GetFileName($Path)
    return ($leaf -match '^\.env(\..*)?$' -or $leaf -match '\.(pem|key|pfx|p12)$' -or $leaf -match '^id_(rsa|ed25519|ecdsa)')
}

function Build-FastBuildVerifyCommand {
    param([string]$DeliverScript, [string]$WtPath, [string[]]$Tests)
    $cmd = "pwsh -NoProfile -File $(Quote-PsSingle $DeliverScript) -Worktree $(Quote-PsSingle $WtPath) -NoPush"
    $cleanTests = @($Tests | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    if ($cleanTests.Count -gt 0) {
        $quoted = ($cleanTests | ForEach-Object { Quote-PsSingle $_ }) -join ','
        $cmd += " -TestProjects $quoted"
    }
    return $cmd
}

function Build-JiraTaskBrief {
    param(
        [string]$JiraKey,
        [string]$RepoName,
        [string]$BranchName,
        [string]$DocsDir,
        [string]$BriefBody,
        [string]$ScopeText,
        [bool]$HasFastBuild,
        [bool]$HasAddMigration
    )
    $rules = [System.Collections.Generic.List[string]]::new()
    $rules.Add('- Edit only the task worktree; never the main checkout or `' + $DocsDir + '/`.')
    $rules.Add('- Use English for code, comments, identifiers, and commit messages.')
    $rules.Add('- Never push, merge, rebase, or call Git outside its gateway.')
    $rules.Add('- Never read, print, or include secrets, credentials, connection files, or secret appsettings values.')
    if ($HasFastBuild) {
        $rules.Add('- Run builds and tests through fast-build, never directly in the task worktree.')
    }
    if ($HasAddMigration) {
        $rules.Add('- If an EF migration is needed, stop with `ORCHESTRATOR_HANDOFF: needs EF migration via add-migration skill`.')
    }
    $scopeBlock = if ([string]::IsNullOrWhiteSpace($ScopeText)) { '' } else { "`nAllowed scope:`n$ScopeText`n" }
    return @"
Jira Task: $JiraKey
Repository: $RepoName
Branch: $BranchName

Requirement:
$BriefBody
$scopeBlock
Mandatory workspace rules:
$($rules -join "`n")
"@
}

function Format-DelegatedLogBlock {
    param([string]$JiraKey, [string]$TaskPath, [string]$VerifyMode, $OrchResult)
    $profName = if ($OrchResult.profile) { [string]$OrchResult.profile } else { 'default' }
    $pEffort = if ($OrchResult.planner -and $OrchResult.planner.effort) { $OrchResult.planner.effort } elseif ($OrchResult.planner -and $OrchResult.planner.model) { $OrchResult.planner.model } else { 'default' }
    $eEffort = if ($OrchResult.executor -and $OrchResult.executor.effort) { $OrchResult.executor.effort } elseif ($OrchResult.executor -and $OrchResult.executor.model) { $OrchResult.executor.model } else { 'default' }
    $pTarget = if ($OrchResult.planner) { "$($OrchResult.planner.target)($pEffort)" } else { 'planner' }
    $eTarget = if ($OrchResult.executor) { "$($OrchResult.executor.target)($eEffort)" } else { 'executor' }
    $helpers = if ($OrchResult.PSObject.Properties['plannerHelpers'] -and $OrchResult.plannerHelpers) { @($OrchResult.plannerHelpers | ForEach-Object { $_.target }) } else { @() }
    $helperTag = if ($helpers.Count -gt 0) { " + [$($helpers -join ', ')]" } else { '' }
    $sec = if ($null -ne $OrchResult.durationMs) { [Math]::Round(([double]$OrchResult.durationMs) / 1000.0, 1) } else { 0 }
    $diffSummary = if ($OrchResult.diffStat) { ($OrchResult.diffStat -replace '\r?\n', '; ').Trim() } else { 'no diff' }
    $status = if ($OrchResult.status) { [string]$OrchResult.status } else { 'unknown' }
    $verdict = switch ($status) {
        'accepted'   { 'accepted (pending main AI diff verification)' }
        'plan-ready' { 'plan-ready (awaiting Step 3 Proposal approval)' }
        default      { "stopped ($status)" }
    }
    return @"
Delegated: orchestrator ($profName`: $pTarget$helperTag -> $eTarget) -> $JiraKey
Brief: $TaskPath   Worktree/branch: $($OrchResult.worktree) / $($OrchResult.branch)
Result: $status, ${sec}s (replan=$($OrchResult.replanCycles), acceptance=$($OrchResult.acceptanceCycles)), $diffSummary
Checked: verify=$VerifyMode; main AI diff check required before handover
Verdict: $verdict
"@.Trim()
}

# ---- Pre-flight & config resolution ----
$Root = Get-RepoRoot $Root
$cfg = Get-ProjectConfig $Root
$upperKey = $Key.ToUpperInvariant()

if ($cfg.repos -notcontains $Repo) { Stop-Wrapper 'invalid-args' "Unknown repo '$Repo': not in ai/project.json repos." }
if ($UseFastBuild -and $VerifyCommand) { Stop-Wrapper 'invalid-args' 'Cannot combine -UseFastBuild and -VerifyCommand.' }
if ($StopAfterPlan -and $PlanFile) { Stop-Wrapper 'invalid-args' 'Cannot combine -StopAfterPlan and -PlanFile.' }
if (-not $BriefFile -and [string]::IsNullOrWhiteSpace($Summary)) { Stop-Wrapper 'invalid-args' 'Provide -BriefFile or -Summary.' }
if (-not (Test-Path -LiteralPath $Worktree)) { Stop-Wrapper 'invalid-args' "Worktree not found: $Worktree" }

$wt = (Resolve-Path -LiteralPath $Worktree).Path
$branch = ([string](Invoke-GatedGit -Root $wt -GitArgs 'rev-parse', '--abbrev-ref', 'HEAD' 2>$null)).Trim()
if (-not $branch) { Stop-Wrapper 'invalid-args' 'Worktree is not a valid git checkout.' }

$briefBody = ''
if ($BriefFile) {
    if (-not (Test-Path -LiteralPath $BriefFile -PathType Leaf)) { Stop-Wrapper 'invalid-args' "BriefFile not found: $BriefFile" }
    if (Test-SensitiveFileName -Path $BriefFile) { Stop-Wrapper 'refused' 'Sensitive brief file blocked.' }
    $briefBody = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $BriefFile).Path, $script:Utf8).Trim()
}
if (-not [string]::IsNullOrWhiteSpace($Summary)) {
    $briefBody = if ($briefBody) { "$Summary`n`n$briefBody" } else { $Summary.Trim() }
}
if ([string]::IsNullOrWhiteSpace($briefBody)) { Stop-Wrapper 'invalid-args' 'Task brief is empty.' }
$briefBody = Hide-Secret $briefBody

$projSkillsDir = if ($cfg.projectSkillsDir) { Join-Path $Root ($cfg.projectSkillsDir -replace '/', '\') } else { Join-Path $Root 'ai-project\skills' }
$projDir = Split-Path -Parent $projSkillsDir
$hasFastBuild = Test-Path -LiteralPath (Join-Path $projSkillsDir 'fast-build\SKILL.md') -PathType Leaf
$hasAddMigration = Test-Path -LiteralPath (Join-Path $projSkillsDir 'add-migration\SKILL.md') -PathType Leaf

$effectiveVerify = $VerifyCommand
$verifyMode = if ($VerifyCommand) { 'custom' } else { 'read-only' }
if ($UseFastBuild) {
    $deliverPath = Join-Path $projDir 'tools\Deliver-JiraTask.ps1'
    if (-not (Test-Path -LiteralPath $deliverPath -PathType Leaf)) {
        Stop-Wrapper 'invalid-args' "Deliver-JiraTask.ps1 not found at '$deliverPath'; cannot wire -UseFastBuild."
    }
    $effectiveVerify = Build-FastBuildVerifyCommand -DeliverScript $deliverPath -WtPath $wt -Tests $TestProjects
    $verifyMode = 'fast-build'
}

$loc = Get-TaskLocation -Cfg $cfg -Root $Root -Source jira -Id $upperKey.ToLowerInvariant() -Repo $Repo
$briefDir = Join-Path ([IO.Path]::GetTempPath()) ('ai-jira-orch-' + $upperKey.ToLowerInvariant() + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force -Path $briefDir | Out-Null
$taskFile = Join-Path $briefDir 'task.md'
$taskContent = Build-JiraTaskBrief -JiraKey $upperKey -RepoName $Repo -BranchName $branch -DocsDir ([string]$cfg.paths.docsDir) -BriefBody $briefBody -ScopeText $Scope -HasFastBuild $hasFastBuild -HasAddMigration $hasAddMigration
[IO.File]::WriteAllText($taskFile, $taskContent, $script:Utf8)

$runId = $upperKey.ToLowerInvariant()
if (-not $DryRun) {
    try { Set-ActiveAiRun -RunId $runId -Key $upperKey -Repo $Repo -Worktree $wt } catch { }
}

$orchPath = if ($OrchestratorScript) { $OrchestratorScript } else { Join-Path $PSScriptRoot 'Invoke-AiOrchestrator.ps1' }
$orchArgs = @('-NoProfile', '-File', $orchPath, '-Worktree', $wt, '-TaskFile', $taskFile, '-RunId', $runId, '-JiraKey', $upperKey, '-Repo', $Repo, '-LogFile', $loc.LogFile)
if ($Profile) { $orchArgs += @('-Profile', $Profile) }
if ($Acceptance) { $orchArgs += @('-Acceptance', $Acceptance) }
if ($Helpers) { $orchArgs += @('-Helpers', $Helpers) }
if ($effectiveVerify) { $orchArgs += @('-VerifyCommand', $effectiveVerify) }
if ($StopAfterPlan) { $orchArgs += '-StopAfterPlan' }
if ($PlanFile) { $orchArgs += @('-PlanFile', $PlanFile) }
if ($Commit) { $orchArgs += '-Commit' }
if ($CommitMessage) { $orchArgs += @('-CommitMessage', $CommitMessage) }
if ($ProfilesPath) { $orchArgs += @('-ProfilesPath', $ProfilesPath) }
if ($RegistryPath) { $orchArgs += @('-RegistryPath', $RegistryPath) }
if ($LocalRegistryPath) { $orchArgs += @('-LocalRegistryPath', $LocalRegistryPath) }
if ($AskScript) { $orchArgs += @('-AskScript', $AskScript) }
if ($WorkerScript) { $orchArgs += @('-WorkerScript', $WorkerScript) }
if ($DryRun) { $orchArgs += '-DryRun' }

$lines = @(& pwsh @orchArgs 2>&1)
$exit = $LASTEXITCODE
$jsonLine = $lines | Where-Object { "$($_)".TrimStart().StartsWith('{') } | Select-Object -Last 1
if (-not $jsonLine) {
    Stop-Wrapper 'failed' ('Orchestrator printed no JSON: ' + (($lines | ForEach-Object { "$_" }) -join "`n"))
}
$orch = "$jsonLine" | ConvertFrom-Json

$resumeCmd = $null
if (-not $DryRun -and $orch.PSObject.Properties['status'] -and $orch.status -eq 'plan-ready' -and $orch.planFile) {
    $resumeCmd = "pwsh -NoProfile -File ai/tools/Invoke-JiraOrchestrator.ps1 -Key $upperKey -Repo $Repo -Worktree $(Quote-PsSingle $wt) -BriefFile $(Quote-PsSingle $taskFile) -PlanFile $(Quote-PsSingle ([string]$orch.planFile))"
    if ($Profile) { $resumeCmd += " -Profile $Profile" }
    if ($UseFastBuild) {
        $resumeCmd += ' -UseFastBuild'
        $cleanTests = @($TestProjects | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        if ($cleanTests.Count -gt 0) { $resumeCmd += ' -TestProjects ' + (($cleanTests | ForEach-Object { Quote-PsSingle $_ }) -join ',') }
    }
    try {
        [void](Update-AiRunState -RunId $runId -Patch @{
                needsDecision = [ordered]@{
                    required      = $true
                    kind          = 'proposal-approval'
                    summary       = "Plan ready for $upperKey (Step 3 Proposal gate). Approve or edit plan.md, then run resumeCommand."
                    where         = [string]$orch.planFile
                    actionCommand = $resumeCmd
                }
            })
    }
    catch { }
}

$resolvedStatus = if ($orch.PSObject.Properties['status'] -and $orch.status) { [string]$orch.status } elseif ($DryRun -and $orch.ok) { 'dry-run' } else { 'failed' }
$out = [ordered]@{
    ok                = [bool]$orch.ok
    dryRun            = [bool]$DryRun
    status            = $resolvedStatus
    key               = $upperKey
    repo              = $Repo
    logFile           = $loc.LogFile
    taskFile          = $taskFile
    verifyMode        = $verifyMode
    verifyCommand     = $(if ($effectiveVerify) { $effectiveVerify } else { $null })
    profile           = $orch.profile
    planner           = $orch.planner
    plannerHelpers    = $(if ($orch.PSObject.Properties['plannerHelpers']) { @($orch.plannerHelpers) } else { @() })
    executor          = $orch.executor
    worktree          = $orch.worktree
    branch            = $orch.branch
    durationMs        = $orch.durationMs
    replanCycles      = $orch.replanCycles
    acceptanceCycles  = $orch.acceptanceCycles
    planFile          = $orch.planFile
    artifactsDir      = $orch.artifactsDir
    diffStat          = $orch.diffStat
    changed           = $orch.changed
    commit            = $orch.commit
    steps             = $orch.steps
    delegatedLogBlock = $(if ($DryRun) { $null } else { Format-DelegatedLogBlock -JiraKey $upperKey -TaskPath $taskFile -VerifyMode $verifyMode -OrchResult $orch })
    resumeCommand     = $resumeCmd
    summary           = $orch.summary
    error             = $orch.error
}
$artifactsDir = [string]$orch.artifactsDir
if ($artifactsDir) {
    New-Item -ItemType Directory -Force -Path $artifactsDir | Out-Null
    [IO.File]::WriteAllText((Join-Path $artifactsDir 'result.json'), ($out | ConvertTo-Json -Depth 12), $script:Utf8)
}
if ($Detail -eq 'full') {
    [Console]::Out.WriteLine(($out | ConvertTo-Json -Compress -Depth 12))
} else {
    $cliStartCount = @($orch.steps | Where-Object { $_.role -match '^(planner|executor|helper)(-|$)' }).Count
    $compact = [ordered]@{
        ok = [bool]$orch.ok; dryRun = [bool]$DryRun; status = $resolvedStatus
        planFile = $orch.planFile; diffStat = $orch.diffStat; cliStartCount = $cliStartCount
        artifactsDir = $artifactsDir; resultFile = $(if ($artifactsDir) { Join-Path $artifactsDir 'result.json' } else { $null })
        taskFile = $taskFile; logFile = $loc.LogFile; worktree = $orch.worktree; commit = $orch.commit
        verifyMode = $verifyMode; verifyCommand = $out.verifyCommand
        # The caller pastes delegatedLogBlock into the task log and runs resumeCommand after -StopAfterPlan.
        delegatedLogBlock = $out.delegatedLogBlock; resumeCommand = $out.resumeCommand
        summary = $orch.summary; error = $orch.error
    }
    [Console]::Out.WriteLine(($compact | ConvertTo-Json -Compress -Depth 4))
}
exit $exit
