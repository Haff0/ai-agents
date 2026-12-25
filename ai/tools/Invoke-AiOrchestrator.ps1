# Single-turn 4-step Planner + Fast Executor orchestrator for a task worktree:
#   1. Plan (Read-only)     : Planner inspects the codebase in the worktree and writes a concrete plan.
#   2. Execute              : Fast Executor edits code inside the worktree and runs optional verification.
#   3. Troubleshoot/Re-plan : After N consecutive failures (default 2) or ORCHESTRATOR_HANDOFF, control returns
#                             to Planner (read-only) to diagnose the root cause and revise the plan.
#   4. Acceptance           : Planner checks the final diff and verification output (ACCEPT or REVISE).
#
# Reasoning effort is locked automatically by the selected profile (ai/agents/orchestrator-profiles.json plus
# optional orchestratorProfiles in registry.local.json) and cannot be overridden via a command-line flag.
#
# Token diet (plan 082): planner effort can differ per phase (profile effortByPhase: plan, replan, acceptance);
# in 'auto' mode (default; -Helpers / -Acceptance or the profile fields helpers / acceptance, 'always' keeps the old
# behaviour) planner helpers are skipped for a small task brief and the planner acceptance step is skipped when
# verification passed and the diff is small (at most 3 files and 60 changed lines).
#
#   pwsh -NoProfile -File ai/tools/Invoke-AiOrchestrator.ps1 -Profile claude-codex -Worktree worktree\wt-Repo\slug -TaskFile task.md [-VerifyCommand "..."] [-StopAfterPlan | -PlanFile plan.md] [-Commit -CommitMessage "..."] [-DryRun]
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Worktree,
    [Parameter(Mandatory)][string]$TaskFile,
    [string]$Profile,
    [string]$VerifyCommand,
    [switch]$StopAfterPlan,
    [string]$PlanFile,
    [ValidateSet('auto', 'always')][string]$Acceptance,
    [ValidateSet('auto', 'always')][string]$Helpers,
    [switch]$Commit,
    [string]$CommitMessage,
    [string]$ProfilesPath,
    [string]$RegistryPath,
    [string]$LocalRegistryPath,
    [string]$AskScript,
    [string]$WorkerScript,
    [string]$ScriptPatchScript,
    [string]$RunId,
    [string]$JiraKey,
    [string]$Repo,
    [string]$LogFile,
    [switch]$DryRun
)
$ErrorActionPreference = 'Stop'

$script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$script:Utf8 = [Text.UTF8Encoding]::new($false)
. (Join-Path $PSScriptRoot '..\hooks\shell-audit-hook.ps1')   # Hide-Secret, Write-AuditRecord
. (Join-Path $PSScriptRoot 'git\lib\GitGateway.ps1')          # Invoke-GatedGit
. (Join-Path $PSScriptRoot 'lib\Orchestrator.ps1')
. (Join-Path $PSScriptRoot 'lib\RunState.ps1')

$script:Watch = [Diagnostics.Stopwatch]::StartNew()
$script:Steps = [System.Collections.Generic.List[object]]::new()
$script:SkippedSteps = [System.Collections.Generic.List[string]]::new()
$script:ArtifactsDir = $null
$script:CurrentPlanFile = $null
$script:EffectiveRunId = $null
$script:LiveDir = $null
$script:ReplanCycles = 0
$script:AcceptanceCycles = 0
$script:ResolvedProfile = $null
$script:Branch = $null
$script:ResolvedWorktree = $null

function Save-RunPlanCopy {
    param([string]$PlanText)
    if (-not $script:EffectiveRunId -or $DryRun) { return }
    try {
        $dir = Get-AiRunDir $script:EffectiveRunId
        Write-Utf8Atomic -Path (Join-Path $dir 'plan.md') -Content $PlanText
    }
    catch { }
}

function Sync-RunState {
    param([hashtable]$Patch)
    if (-not $script:EffectiveRunId -or $DryRun) { return }
    try { [void](Update-AiRunState -RunId $script:EffectiveRunId -Patch $Patch) } catch { }
}

function Log-RunEvent {
    param([string]$Phase, [string]$Status, [string]$Message, [string]$Agent = $null, [string]$Model = $null, [Nullable[int]]$DurationMs = $null, [string]$LiveLog = $null)
    if (-not $script:EffectiveRunId -or $DryRun) { return }
    try { Add-AiRunEvent -RunId $script:EffectiveRunId -Phase $Phase -Status $Status -Message $Message -Agent $Agent -Model $Model -DurationMs $DurationMs -LiveLog $LiveLog } catch { }
}

function Write-OrchestratorAudit {
    param([bool]$Ok, [string]$Status, [string]$ErrorText)
    if ($DryRun) { return }
    try {
        $p = $script:ResolvedProfile
        Write-AuditRecord -Record ([ordered]@{
                type             = 'orchestrator-run'
                ts               = (Get-Date).ToString('o')
                ai               = $(if ($env:AI_CALLER) { $env:AI_CALLER } else { 'unknown' })
                profile          = $(if ($p) { $p.name } else { $Profile })
                planner          = $(if ($p) { $p.planner } else { $null })
                plannerHelpers   = $(if ($p) { @($p.plannerHelpers) } else { @() })
                executor         = $(if ($p) { $p.executor } else { $null })
                ok               = $Ok
                status           = $Status
                replanCycles     = $script:ReplanCycles
                acceptanceCycles = $script:AcceptanceCycles
                stepCount        = $script:Steps.Count
                durationMs       = [int]$script:Watch.ElapsedMilliseconds
                error            = $ErrorText
            })
    }
    catch { [Console]::Error.WriteLine("Invoke-AiOrchestrator: audit record not written: $($_.Exception.Message)") }
}

function Complete-Orchestrator {
    param([bool]$Ok, [string]$Status, [string]$Summary, [string]$ErrorText, [string]$DiffStat = $null, [string[]]$Changed = @(), [string]$CommitSha = $null)
    Write-OrchestratorAudit -Ok $Ok -Status $Status -ErrorText $ErrorText
    if ($script:EffectiveRunId -and -not $DryRun) {
        $wfStep = switch ($Status) {
            'plan-ready' { 3 }
            'accepted'   { 5 }
            default      { 4 }
        }
        $needsDec = [ordered]@{ required = $false; kind = $null; summary = $null; where = $null; actionCommand = $null }
        if ($Status -eq 'plan-ready') {
            $needsDec = [ordered]@{ required = $true; kind = 'proposal-approval'; summary = 'Plan ready for Step 3 Proposal review before execution.'; where = $script:CurrentPlanFile; actionCommand = $null }
        }
        elseif ($Status -in 'blocked', 'escalated', 'needs-review') {
            $needsDec = [ordered]@{ required = $true; kind = $Status; summary = (Limit-PromptText -Text $Summary -MaxChars 400); where = $(if ($LogFile) { $LogFile } else { $script:CurrentPlanFile }); actionCommand = $null }
        }
        elseif ($Status -eq 'accepted') {
            $needsDec = [ordered]@{ required = $true; kind = 'handover-review'; summary = 'Planner accepted changes; review diff and run Finish-Task / PR.'; where = $script:ResolvedWorktree; actionCommand = $null }
        }
        Sync-RunState @{
            workflowStep     = $wfStep
            step             = $Status
            status           = $Status
            activeAgents     = @()
            replanCycles     = $script:ReplanCycles
            acceptanceCycles = $script:AcceptanceCycles
            planFile         = $script:CurrentPlanFile
            needsDecision    = $needsDec
            summary          = (Limit-PromptText -Text $Summary -MaxChars 1200)
            error            = $ErrorText
        }
        Log-RunEvent -Phase 'complete' -Status $Status -Message $(if ($ErrorText) { $ErrorText } else { "Orchestrator finished ($Status)." }) -DurationMs ([int]$script:Watch.ElapsedMilliseconds)
    }
    $payload = [ordered]@{
        ok               = $Ok
        status           = $Status
        runId            = $script:EffectiveRunId
        profile          = $(if ($script:ResolvedProfile) { $script:ResolvedProfile.name } else { $Profile })
        planner          = $(if ($script:ResolvedProfile) { $script:ResolvedProfile.planner } else { $null })
        plannerHelpers   = $(if ($script:ResolvedProfile) { @($script:ResolvedProfile.plannerHelpers) } else { @() })
        executor         = $(if ($script:ResolvedProfile) { $script:ResolvedProfile.executor } else { $null })
        worktree         = $script:ResolvedWorktree
        branch           = $script:Branch
        durationMs       = [int]$script:Watch.ElapsedMilliseconds
        replanCycles     = $script:ReplanCycles
        acceptanceCycles = $script:AcceptanceCycles
        steps            = @($script:Steps)
        skipped          = @($script:SkippedSteps)
        diffStat        = $DiffStat
        changed          = $Changed
        commit           = $CommitSha
        planFile         = $script:CurrentPlanFile
        artifactsDir     = $script:ArtifactsDir
        summary          = $Summary
        error            = $ErrorText
    }
    [Console]::Out.WriteLine(($payload | ConvertTo-Json -Compress -Depth 8))
    exit $(if ($Ok) { 0 } else { 1 })
}

function Test-BlockedTaskFile {
    param([string]$FullPath)
    $leaf = [IO.Path]::GetFileName($FullPath)
    if ($leaf -match '^\.env(\..*)?$' -or $leaf -match '\.(pem|key|pfx|p12)$' -or $leaf -match '^id_(rsa|ed25519|ecdsa)') { return $true }
    return $false
}

# Role and model of the call being made, read by the hooks and workers that write run activity (AI_AGENT_ROLE, AI_MODEL).
function Set-AgentEnv {
    param([string]$Role, [string]$Model)
    $saved = @{ Role = $env:AI_AGENT_ROLE; Model = $env:AI_MODEL }
    if ($Role) { $env:AI_AGENT_ROLE = $Role } else { Remove-Item Env:AI_AGENT_ROLE -ErrorAction SilentlyContinue }
    if ($Model) { $env:AI_MODEL = $Model } else { Remove-Item Env:AI_MODEL -ErrorAction SilentlyContinue }
    return $saved
}

function Restore-AgentEnv {
    param($Saved)
    if ($null -eq $Saved.Role) { Remove-Item Env:AI_AGENT_ROLE -ErrorAction SilentlyContinue } else { $env:AI_AGENT_ROLE = $Saved.Role }
    if ($null -eq $Saved.Model) { Remove-Item Env:AI_MODEL -ErrorAction SilentlyContinue } else { $env:AI_MODEL = $Saved.Model }
}

function Invoke-JsonScript {
    param([string]$ScriptPath, [string[]]$ScriptArgs, [string]$Role = '', [string]$Model = '')
    $savedEnv = Set-AgentEnv -Role $Role -Model $Model
    try {
        $lines = @(& pwsh -NoProfile -File $ScriptPath @ScriptArgs 2>&1)
        $exit = $LASTEXITCODE
    }
    finally { Restore-AgentEnv $savedEnv }
    $jsonLine = $lines | Where-Object { "$($_)".TrimStart().StartsWith('{') } | Select-Object -Last 1
    $parsed = $null
    if ($jsonLine) { try { $parsed = "$jsonLine" | ConvertFrom-Json } catch { } }
    return [ordered]@{ exit = $exit; json = $parsed; raw = (($lines | ForEach-Object { "$_" }) -join "`n") }
}

function Get-WorktreeSnapshot {
    param([string]$WorktreePath)
    $changed = @(Invoke-GatedGit -Root $WorktreePath -GitArgs 'status', '--short' 2>$null | Where-Object { $_ -notmatch ' \.ai-worker-.*-last\.md$' })
    $diffStat = ((Invoke-GatedGit -Root $WorktreePath -GitArgs 'diff', '--stat', 'HEAD' 2>$null) -join "`n").Trim()
    # Zero-context diff: only the changed lines. The prompt builders cap it per target.
    $diffRaw = ((Invoke-GatedGit -Root $WorktreePath -GitArgs 'diff', '-U0', 'HEAD' 2>$null) -join "`n").Trim()
    $summary = "Changed files:`n" + ($(if ($changed.Count -gt 0) { $changed -join "`n" } else { '(none)' })) +
               "`n`nDiff stat:`n" + ($(if ($diffStat) { $diffStat } else { '(none)' })) +
               "`n`nDiff:`n" + (Hide-Secret $diffRaw)

    # Size of the change: files from `status --short` (includes untracked), changed lines from `diff --numstat`
    # plus the line count of untracked files (a new directory counts as large).
    $lineCount = 0
    foreach ($ns in @(Invoke-GatedGit -Root $WorktreePath -GitArgs 'diff', '--numstat', 'HEAD' 2>$null)) {
        $cols = "$ns" -split "`t"
        if ($cols.Count -lt 3) { continue }
        if ($cols[0] -match '^\d+$' -and $cols[1] -match '^\d+$') { $lineCount += [int]$cols[0] + [int]$cols[1] } else { $lineCount += 1000 }
    }
    foreach ($c in $changed) {
        if ("$c" -notmatch '^\?\? (.+)$') { continue }
        $raw = $Matches[1].Trim()
        # Git quotes and escapes unusual names; such a path cannot be read back here, so count it as large (fail safe:
        # acceptance is then not skipped).
        if ($raw.StartsWith('"')) { $lineCount += 1000; continue }
        $full = Join-Path $WorktreePath $raw
        if ($raw.EndsWith('/') -or (Test-Path -LiteralPath $full -PathType Container)) { $lineCount += 1000 }
        elseif (Test-Path -LiteralPath $full -PathType Leaf) {
            try { $lineCount += @([IO.File]::ReadLines($full) | Select-Object -First 500).Count } catch { $lineCount += 1000 }
        }
        else { $lineCount += 1000 }
    }
    return [ordered]@{ changed = $changed; diffStat = $diffStat; summary = $summary; fileCount = $changed.Count; lineCount = $lineCount }
}

function Invoke-CommitChanges {
    param([string]$WorktreePath, [string]$Message)
    Invoke-GatedGit -Root $WorktreePath -GitArgs 'add', '-A', '--', '.', ':!.ai-worker-*-last.md' 2>&1 | Out-Null
    Invoke-GatedGit -Root $WorktreePath -GitArgs 'diff', '--cached', '--quiet' 2>&1 | Out-Null
    if ($LASTEXITCODE -eq 0) { return 'nothing-to-commit' }
    Invoke-GatedGit -Root $WorktreePath -GitArgs 'commit', '-q', '-m', $Message 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "git commit exited $LASTEXITCODE" }
    return ([string](Invoke-GatedGit -Root $WorktreePath -GitArgs 'rev-parse', '--short', 'HEAD')).Trim()
}

function Invoke-PlannerHelpersPhase {
    param([string]$TaskText, $AskPath, $Prof)
    $helpers = @($Prof.plannerHelpers)
    if ($helpers.Count -eq 0) { return '' }

    $jobs = @()
    $activeList = @()
    $startedIso = (Get-Date).ToUniversalTime().ToString('o')
    for ($i = 0; $i -lt $helpers.Count; $i++) {
        $h = $helpers[$i]
        $promptPath = Join-Path $script:ArtifactsDir "helper-$($i + 1)-$($h.target)-prompt.md"
        $replyPath = Join-Path $script:ArtifactsDir "helper-$($i + 1)-$($h.target)-reply.md"
        $liveName = "01a-helper-$($i + 1)-$($h.target).log"
        $livePath = if ($script:LiveDir) { Join-Path $script:LiveDir $liveName } else { '' }
        $promptText = New-HelperReadPrompt -TaskText $TaskText -HelperTarget $h.target -HelperIndex $i -HelperCount $helpers.Count
        [IO.File]::WriteAllText($promptPath, $promptText, $script:Utf8)
        $argsList = @('-Target', $h.target, '-PromptFile', $promptPath, '-WorkDir', $script:ResolvedWorktree, '-TimeoutSec', [string]$Prof.limits.helperTimeoutSec)
        if ($h.model) { $argsList += @('-Model', $h.model) }
        if ($h.effort) { $argsList += @('-Effort', $h.effort) }
        if ($livePath) { $argsList += @('-LiveLogFile', $livePath) }
        if ($RegistryPath) { $argsList += @('-RegistryPath', $RegistryPath) }
        if ($LocalRegistryPath) { $argsList += @('-LocalRegistryPath', $LocalRegistryPath) }
        $jobs += [pscustomobject]@{ Index = $i; Helper = $h; ReplyPath = $replyPath; LiveName = $liveName; ArgsList = $argsList; Role = "helper-$($i + 1)"; Model = [string]$h.model }
        $activeList += [ordered]@{ role = "helper-$($i + 1)"; target = $h.target; model = $h.model; effort = $h.effort; status = 'running'; startedAt = $startedIso; liveLog = $liveName }
    }
    Sync-RunState @{ workflowStep = 2; step = 'helper-read'; status = 'running'; activeAgents = $activeList }
    Log-RunEvent -Phase 'helper-read' -Status 'started' -Message "Started $($helpers.Count) parallel read-only helper(s)."

    $PwshPath = [Diagnostics.Process]::GetCurrentProcess().MainModule.FileName
    $HelperCwd = (Get-Location).ProviderPath
    $results = @($jobs | ForEach-Object -ThrottleLimit 4 -Parallel {
            $j = $_
            $sw = [Diagnostics.Stopwatch]::StartNew()
            # Helpers run in parallel and share this process, so the role and model go to each child through its own
            # environment block instead of $env: (which would race between helpers).
            $psi = [Diagnostics.ProcessStartInfo]::new($using:PwshPath)
            foreach ($a in (@('-NoProfile', '-File', $using:AskPath) + @($j.ArgsList))) { [void]$psi.ArgumentList.Add([string]$a) }
            $psi.WorkingDirectory = $using:HelperCwd
            $psi.UseShellExecute = $false
            $psi.RedirectStandardOutput = $true
            $psi.RedirectStandardError = $true
            $psi.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
            $psi.StandardErrorEncoding = [Text.UTF8Encoding]::new($false)
            $psi.Environment['AI_AGENT_ROLE'] = $j.Role
            if ($j.Model) { $psi.Environment['AI_MODEL'] = $j.Model } else { [void]$psi.Environment.Remove('AI_MODEL') }
            $proc = [Diagnostics.Process]::Start($psi)
            $errTask = $proc.StandardError.ReadToEndAsync()
            $outText = $proc.StandardOutput.ReadToEnd()
            $proc.WaitForExit()
            $lines = @((($errTask.Result + "`n" + $outText) -split "\r?\n") | Where-Object { $_ -ne '' })
            $jsonLine = $lines | Where-Object { "$($_)".TrimStart().StartsWith('{') } | Select-Object -Last 1
            $parsed = $null
            if ($jsonLine) { try { $parsed = "$jsonLine" | ConvertFrom-Json } catch { } }
            [pscustomobject]@{
                Index      = $j.Index
                Helper     = $j.Helper
                ReplyPath  = $j.ReplyPath
                LiveName   = $j.LiveName
                Json       = $parsed
                Raw        = (($lines | ForEach-Object { "$_" }) -join "`n")
                DurationMs = [int]$sw.ElapsedMilliseconds
            }
        } | Sort-Object Index)

    $sections = [System.Collections.Generic.List[string]]::new()
    foreach ($r in $results) {
        $ok = ($r.Json -and [bool]$r.Json.ok)
        $text = if ($r.Json -and $r.Json.summary) { [string]$r.Json.summary } else { Limit-PromptText -Text $r.Raw -MaxChars 600 }
        $err = if ($ok) { $null } elseif ($r.Json -and $r.Json.error) { [string]$r.Json.error } else { 'helper-failed' }
        [IO.File]::WriteAllText($r.ReplyPath, $text, $script:Utf8)
        $script:Steps.Add([ordered]@{
                phase      = 'helper-read'
                role       = 'planner-helper'
                target     = $r.Helper.target
                model      = $r.Helper.model
                effort     = $r.Helper.effort
                ok         = $ok
                durationMs = $r.DurationMs
                error      = $err
            })
        Log-RunEvent -Phase 'helper-read' -Status $(if ($ok) { 'ok' } else { 'failed' }) -Message $(if ($ok) { "Helper $($r.Helper.target) finished." } else { "Helper $($r.Helper.target) failed: $err" }) -Agent $r.Helper.target -Model $r.Helper.model -DurationMs $r.DurationMs -LiveLog $r.LiveName
        if ($ok) {
            $sections.Add("[$($r.Helper.target)]`n" + (Limit-PromptText -Text $text -MaxChars 1000))
        }
    }
    Sync-RunState @{ activeAgents = @() }
    return ($sections -join "`n`n")
}

function Invoke-PlannerPhase {
    param([string]$PhaseName, [string]$PromptText, [string]$ArtifactName, $AskPath, $Prof)
    $promptPath = Join-Path $script:ArtifactsDir "$ArtifactName-prompt.md"
    [IO.File]::WriteAllText($promptPath, $PromptText, $script:Utf8)
    $liveName = "$ArtifactName-$($Prof.planner.target).log"
    $livePath = if ($script:LiveDir) { Join-Path $script:LiveDir $liveName } else { '' }
    $phaseEffort = if ($Prof.effortByPhase -and $Prof.effortByPhase.Contains($PhaseName)) { $Prof.effortByPhase[$PhaseName] } else { $Prof.planner.effort }
    $argsList = @('-Target', $Prof.planner.target, '-PromptFile', $promptPath, '-WorkDir', $script:ResolvedWorktree, '-TimeoutSec', [string]$Prof.limits.plannerTimeoutSec)
    if ($Prof.planner.model) { $argsList += @('-Model', $Prof.planner.model) }
    if ($phaseEffort) { $argsList += @('-Effort', $phaseEffort) }
    if ($livePath) { $argsList += @('-LiveLogFile', $livePath) }
    if ($RegistryPath) { $argsList += @('-RegistryPath', $RegistryPath) }
    if ($LocalRegistryPath) { $argsList += @('-LocalRegistryPath', $LocalRegistryPath) }

    $wfStep = switch ($PhaseName) { 'plan' { 2 } 'replan' { 4 } default { 5 } }
    Sync-RunState @{
        workflowStep = $wfStep
        step         = $PhaseName
        status       = 'running'
        activeAgents = @([ordered]@{ role = "planner-$PhaseName"; target = $Prof.planner.target; model = $Prof.planner.model; effort = $phaseEffort; status = 'running'; startedAt = (Get-Date).ToUniversalTime().ToString('o'); liveLog = $liveName })
    }
    Log-RunEvent -Phase $PhaseName -Status 'started' -Message "Planner ($($Prof.planner.target)) started $PhaseName." -Agent $Prof.planner.target -Model $Prof.planner.model -LiveLog $liveName

    $sw = [Diagnostics.Stopwatch]::StartNew()
    $res = Invoke-JsonScript -ScriptPath $AskPath -ScriptArgs $argsList -Role "planner-$PhaseName" -Model ([string]$Prof.planner.model)
    $ok = ($res.json -and [bool]$res.json.ok)
    $text = if ($res.json -and $res.json.summary) { [string]$res.json.summary } else { Limit-PromptText -Text $res.raw -MaxChars 1000 }
    [IO.File]::WriteAllText((Join-Path $script:ArtifactsDir "$ArtifactName-reply.md"), $text, $script:Utf8)
    $dur = [int]$sw.ElapsedMilliseconds
    $err = if ($ok) { $null } elseif ($res.json -and $res.json.error) { [string]$res.json.error } else { 'planner-failed' }
    $script:Steps.Add([ordered]@{
            phase      = $PhaseName
            role       = 'planner'
            target     = $Prof.planner.target
            model      = $Prof.planner.model
            effort     = $phaseEffort
            ok         = $ok
            durationMs = $dur
            error      = $err
        })
    Sync-RunState @{ activeAgents = @(); replanCycles = $script:ReplanCycles; acceptanceCycles = $script:AcceptanceCycles }
    Log-RunEvent -Phase $PhaseName -Status $(if ($ok) { 'ok' } else { 'failed' }) -Message $(if ($ok) { "Planner finished $PhaseName." } else { "Planner $PhaseName failed: $err" }) -Agent $Prof.planner.target -Model $Prof.planner.model -DurationMs $dur -LiveLog $liveName
    return [ordered]@{ ok = $ok; text = $text; error = $(if ($err) { $err } else { 'planner-failed' }) }
}

function Invoke-ExecutorPhase {
    param([string]$PromptText, [string]$ArtifactName, $WorkerPath, $Prof)
    $promptPath = Join-Path $script:ArtifactsDir "$ArtifactName-prompt.md"
    [IO.File]::WriteAllText($promptPath, $PromptText, $script:Utf8)
    $liveName = "$ArtifactName-$($Prof.executor.target).log"
    $livePath = if ($script:LiveDir) { Join-Path $script:LiveDir $liveName } else { '' }
    $isPatch = ($Prof.executor.mode -eq 'script-patch')
    if ($isPatch) {
        # Plan 082 phase 11: a text-only AI (gateway combo or ask-ai target) answers with a patch script that
        # Invoke-ScriptPatch.ps1 validates and runs in the worktree. Context files are the existing worktree files the
        # executor prompt (task + plan) names.
        $WorkerPath = if ($ScriptPatchScript) { $ScriptPatchScript } else { Join-Path $PSScriptRoot 'Invoke-ScriptPatch.ps1' }
        $files = @([regex]::Matches($PromptText, '[A-Za-z0-9_.\-]+(?:[\\/][A-Za-z0-9_.\-]+)*\.[A-Za-z0-9]{1,8}') | ForEach-Object { $_.Value -replace '\\', '/' } |
                Select-Object -Unique | Where-Object { Test-Path -LiteralPath (Join-Path $script:ResolvedWorktree $_) -PathType Leaf } | Select-Object -First 8)
        $argsList = @('-Worktree', $script:ResolvedWorktree, '-TaskFile', $promptPath, '-ArtifactsDir', $script:ArtifactsDir, '-TimeoutSec', [string][Math]::Min(3600, [int]$Prof.limits.executorTimeoutSec))
        if ($Prof.executor.combo) { $argsList += @('-Combo', $Prof.executor.combo) } else { $argsList += @('-Target', $Prof.executor.target) }
        if ($files.Count -gt 0) { $argsList += @('-Files', ($files -join ',')) }
    }
    else {
        $argsList = @('-Target', $Prof.executor.target, '-Worktree', $script:ResolvedWorktree, '-PromptFile', $promptPath, '-TimeoutSec', [string]$Prof.limits.executorTimeoutSec)
        if ($Prof.executor.model) { $argsList += @('-Model', $Prof.executor.model) }
        if ($Prof.executor.effort) { $argsList += @('-Effort', $Prof.executor.effort) }
        if ($livePath) { $argsList += @('-LiveLogFile', $livePath) }
        if ($LocalRegistryPath) { $argsList += @('-LocalRegistryPath', $LocalRegistryPath) }
    }

    Sync-RunState @{
        workflowStep = 4
        step         = 'execute'
        status       = 'running'
        activeAgents = @([ordered]@{ role = 'executor'; target = $Prof.executor.target; model = $Prof.executor.model; effort = $Prof.executor.effort; status = 'running'; startedAt = (Get-Date).ToUniversalTime().ToString('o'); liveLog = $liveName })
    }
    Log-RunEvent -Phase 'execute' -Status 'started' -Message "Executor ($($Prof.executor.target)) started $ArtifactName." -Agent $Prof.executor.target -Model $Prof.executor.model -LiveLog $liveName

    $sw = [Diagnostics.Stopwatch]::StartNew()
    $res = Invoke-JsonScript -ScriptPath $WorkerPath -ScriptArgs $argsList -Role 'executor' -Model ([string]$Prof.executor.model)
    $ok = ($res.json -and [bool]$res.json.ok)
    $reply = ''
    if ($isPatch -and $res.json) {
        # Invoke-ScriptPatch prints ok, connection, patchFile, edits, diffStat, error, rounds.
        $reply = "Script patch via $($res.json.connection): $($res.json.edits) edit(s) in $($res.json.rounds) round(s); patch file $($res.json.patchFile); diff $($res.json.diffStat)" + $(if ($res.json.error) { "; error: $($res.json.error)" } else { '' })
    }
    elseif ($res.json -and $res.json.lastMessageFile -and (Test-Path -LiteralPath ([string]$res.json.lastMessageFile) -PathType Leaf)) {
        $reply = [IO.File]::ReadAllText([string]$res.json.lastMessageFile, $script:Utf8)
    }
    elseif ($res.json -and $res.json.error) { $reply = [string]$res.json.error }
    else { $reply = Limit-PromptText -Text $res.raw -MaxChars 1500 }

    [IO.File]::WriteAllText((Join-Path $script:ArtifactsDir "$ArtifactName-reply.md"), $reply, $script:Utf8)
    $dur = [int]$sw.ElapsedMilliseconds
    $err = if ($ok) { $null } elseif ($res.json -and $res.json.error) { [string]$res.json.error } else { 'executor-failed' }
    $script:Steps.Add([ordered]@{
            phase      = 'execute'
            role       = 'executor'
            target     = $Prof.executor.target
            model      = $Prof.executor.model
            effort     = $Prof.executor.effort
            ok         = $ok
            durationMs = $dur
            error      = $err
        })
    Sync-RunState @{ activeAgents = @() }
    Log-RunEvent -Phase 'execute' -Status $(if ($ok) { 'ok' } else { 'failed' }) -Message $(if ($ok) { "Executor finished $ArtifactName." } else { "Executor failed: $err" }) -Agent $Prof.executor.target -Model $Prof.executor.model -DurationMs $dur -LiveLog $liveName
    return [ordered]@{ ok = $ok; reply = $reply; error = $(if ($err) { $err } else { 'executor-failed' }) }
}

function Invoke-ExecuteWithReplanLoop {
    param([string]$TaskText, [ref]$PlanRef, [string]$InitialFeedback, $AskPath, $WorkerPath, $Prof)
    $consecutiveFailures = 0
    $feedback = $InitialFeedback
    $execIndex = 0
    $lastReply = ''
    $lastVerify = 'Not configured.'

    while ($true) {
        $execIndex++
        $execPrompt = New-ExecutorPrompt -TaskText $TaskText -PlanText $PlanRef.Value -VerifyCommand $VerifyCommand -FeedbackText $feedback -ExecutorTarget $Prof.executor.target
        $exec = Invoke-ExecutorPhase -PromptText $execPrompt -ArtifactName "exec-$($script:ReplanCycles)-$execIndex" -WorkerPath $WorkerPath -Prof $Prof
        $lastReply = $exec.reply

        $handoffReason = Test-ExecutorHandoff -ReplyText $exec.reply
        $verifyOk = $true
        $failureReason = $null

        if ($handoffReason) {
            $failureReason = "Executor requested handoff: $handoffReason"
        }
        elseif (-not $exec.ok) {
            $failureReason = "Executor failed ($($exec.error)): $(Limit-PromptText -Text $exec.reply -MaxChars 800)"
        }
        elseif ($VerifyCommand) {
            $verLiveName = "02-verify-$($script:ReplanCycles)-$execIndex.log"
            $verLivePath = if ($script:LiveDir) { Join-Path $script:LiveDir $verLiveName } else { '' }
            Sync-RunState @{
                workflowStep = 5
                step         = 'verify'
                status       = 'running'
                activeAgents = @([ordered]@{ role = 'verify'; target = 'verify-cmd'; model = $null; effort = $null; status = 'running'; startedAt = (Get-Date).ToUniversalTime().ToString('o'); liveLog = $verLiveName })
            }
            Log-RunEvent -Phase 'verify' -Status 'started' -Message 'Running verification command.' -Agent 'system' -LiveLog $verLiveName
            $savedEnv = Set-AgentEnv -Role 'verify' -Model ''
            try { $ver = Invoke-VerifyCommand -CommandText $VerifyCommand -WorktreePath $script:ResolvedWorktree -TimeoutSec $Prof.limits.verifyTimeoutSec -LiveLogFile $verLivePath }
            finally { Restore-AgentEnv $savedEnv }
            Sync-RunState @{ activeAgents = @() }
            $script:Steps.Add([ordered]@{ phase = 'verify'; role = 'system'; ok = $ver.ok; exitCode = $ver.exitCode; durationMs = $ver.durationMs; error = $(if ($ver.ok) { $null } else { 'verify-failed' }) })
            Log-RunEvent -Phase 'verify' -Status $(if ($ver.ok) { 'ok' } else { 'failed' }) -Message $(if ($ver.ok) { 'Verification passed.' } else { "Verification failed (exit $($ver.exitCode))." }) -Agent 'system' -DurationMs $ver.durationMs -LiveLog $verLiveName
            $lastVerify = "exit=$($ver.exitCode)`n$($ver.output)"
            if (-not $ver.ok) {
                $verifyOk = $false
                $failureReason = "Verification failed (exit $($ver.exitCode)): $($ver.output)"
            }
        }

        if ($exec.ok -and $verifyOk -and -not $handoffReason) {
            return [ordered]@{ status = 'ready'; reply = $lastReply; verify = $lastVerify; reason = $null }
        }

        $consecutiveFailures++
        $needsReplan = ([bool]$handoffReason) -or ($consecutiveFailures -ge $Prof.limits.executorFailuresBeforeReplan)
        if (-not $needsReplan) {
            $feedback = $failureReason
            continue
        }

        if ($script:ReplanCycles -ge $Prof.limits.maxReplanCycles) {
            return [ordered]@{ status = 'escalated'; reply = $lastReply; verify = $lastVerify; reason = "Re-plan limit ($($Prof.limits.maxReplanCycles)) reached. Last failure: $failureReason" }
        }

        $script:ReplanCycles++
        $snap = Get-WorktreeSnapshot -WorktreePath $script:ResolvedWorktree
        $replanPrompt = New-ReplanPrompt -TaskText $TaskText -CurrentPlan $PlanRef.Value -FailureReason $failureReason -DiffSummary $snap.summary -PlannerTarget $Prof.planner.target
        $replan = Invoke-PlannerPhase -PhaseName 'replan' -PromptText $replanPrompt -ArtifactName "replan-$($script:ReplanCycles)" -AskPath $AskPath -Prof $Prof
        if (-not $replan.ok) {
            return [ordered]@{ status = 'failed'; reply = $lastReply; verify = $lastVerify; reason = "Planner re-plan call failed ($($replan.error)): $($replan.text)" }
        }

        $verdict = Parse-PlannerVerdict -Text $replan.text -Phase 'replan'
        if ($verdict -eq 'BLOCKED') {
            return [ordered]@{ status = 'blocked'; reply = $replan.text; verify = $lastVerify; reason = $replan.text }
        }

        $PlanRef.Value = $replan.text
        $script:CurrentPlanFile = Join-Path $script:ArtifactsDir "plan-v$($script:ReplanCycles + 1).md"
        [IO.File]::WriteAllText($script:CurrentPlanFile, $PlanRef.Value, $script:Utf8)
        Save-RunPlanCopy -PlanText $PlanRef.Value
        $consecutiveFailures = 0
        $feedback = "Planner diagnosed the failure and revised the plan above. Follow the revised plan."
    }
}

# ---- Pre-flight checks ----
if ([int]($env:AI_CALL_DEPTH) -ge 1) { Complete-Orchestrator $false 'refused' 'Nested orchestration refused.' 'nested call refused (AI_CALL_DEPTH >= 1)' }
if ($StopAfterPlan -and $PlanFile) { Complete-Orchestrator $false 'invalid-args' 'Cannot combine -StopAfterPlan and -PlanFile.' 'cannot combine -StopAfterPlan and -PlanFile' }
if ($Commit -and [string]::IsNullOrWhiteSpace($CommitMessage)) { Complete-Orchestrator $false 'invalid-args' 'Commit requires CommitMessage.' '-Commit requires -CommitMessage' }
if ($CommitMessage -and $CommitMessage -match '[\r\n]') { Complete-Orchestrator $false 'invalid-args' 'CommitMessage must be one line.' 'CommitMessage must be one line' }
if (-not (Test-Path -LiteralPath $TaskFile -PathType Leaf)) { Complete-Orchestrator $false 'invalid-args' 'Task file not found.' "task file not found: $TaskFile" }
if ($PlanFile -and -not (Test-Path -LiteralPath $PlanFile -PathType Leaf)) { Complete-Orchestrator $false 'invalid-args' 'Plan file not found.' "plan file not found: $PlanFile" }
if (-not (Test-Path -LiteralPath $Worktree)) { Complete-Orchestrator $false 'invalid-args' 'Worktree not found.' "worktree not found: $Worktree" }

$fullTask = [IO.Path]::GetFullPath($TaskFile, (Get-Location).Path)
if (Test-BlockedTaskFile -FullPath $fullTask) { Complete-Orchestrator $false 'refused' 'Sensitive task file blocked.' 'sensitive-file' }
$fullPlan = $null
if ($PlanFile) {
    $fullPlan = [IO.Path]::GetFullPath($PlanFile, (Get-Location).Path)
    if (Test-BlockedTaskFile -FullPath $fullPlan) { Complete-Orchestrator $false 'refused' 'Sensitive plan file blocked.' 'sensitive-file' }
}

$wt = (Resolve-Path -LiteralPath $Worktree).Path
$script:ResolvedWorktree = $wt
$branch = ([string](Invoke-GatedGit -Root $wt -GitArgs 'rev-parse', '--abbrev-ref', 'HEAD' 2>$null)).Trim()
$script:Branch = $branch
if (-not $branch) { Complete-Orchestrator $false 'invalid-args' 'Not a git worktree.' 'not a git worktree' }
if ($branch -in 'main', 'master', 'HEAD') { Complete-Orchestrator $false 'refused' 'Cannot run on protected branch.' "refusing branch '$branch': use a task worktree on its own branch" }
if ($wt -notmatch '[\\/]wt-[^\\/]+[\\/][^\\/]+') { Complete-Orchestrator $false 'refused' 'Invalid worktree path.' "worktree must be worktree\wt-<Repo>\<slug>: $wt" }
if ($wt -eq $script:RepoRoot) { Complete-Orchestrator $false 'refused' 'Cannot run on main checkout.' 'refusing the main checkout' }

$profilesFile = if ($ProfilesPath) { $ProfilesPath } else { Join-Path $script:RepoRoot 'ai\agents\orchestrator-profiles.json' }
$localFile = if ($LocalRegistryPath) { $LocalRegistryPath } else { Join-Path $script:RepoRoot 'ai\agents\registry.local.json' }
$askPath = if ($AskScript) { $AskScript } else { Join-Path $PSScriptRoot 'ask-ai.ps1' }
$workerPath = if ($WorkerScript) { $WorkerScript } else { Join-Path $PSScriptRoot 'Invoke-AiWorker.ps1' }

try {
    $script:ResolvedProfile = Resolve-OrchestratorProfile -ProfileName $Profile -ProfilesPath $profilesFile -LocalRegistryPath $localFile
}
catch {
    Complete-Orchestrator $false 'invalid-profile' $_.Exception.Message $_.Exception.Message
}
$prof = $script:ResolvedProfile
$helpersMode = if ($Helpers) { $Helpers } else { $prof.helpers }
$acceptanceMode = if ($Acceptance) { $Acceptance } else { $prof.acceptance }

if ($DryRun) {
    $dryPayload = [ordered]@{
        dryRun        = $true
        ok            = $true
        profile       = $prof.name
        description   = $prof.description
        effortLocked   = $true
        planner        = $prof.planner
        effortByPhase  = $prof.effortByPhase
        plannerHelpers = @($prof.plannerHelpers)
        helpers        = $helpersMode
        acceptance     = $acceptanceMode
        executor       = $prof.executor
        limits        = $prof.limits
        worktree      = $wt
        branch        = $branch
        verifyCommand = $(if ($VerifyCommand) { $VerifyCommand } else { $null })
        stopAfterPlan = [bool]$StopAfterPlan
        planFile      = $fullPlan
        commit        = [bool]$Commit
    }
    [Console]::Out.WriteLine(($dryPayload | ConvertTo-Json -Compress -Depth 8))
    exit 0
}

$taskRaw = [IO.File]::ReadAllText($fullTask, $script:Utf8)
if ([string]::IsNullOrWhiteSpace($taskRaw)) { Complete-Orchestrator $false 'invalid-args' 'Task file is empty.' 'task file is empty' }
$taskText = Hide-Secret $taskRaw

$script:ArtifactsDir = Join-Path ([IO.Path]::GetTempPath()) ('ai-orchestrator-' + [guid]::NewGuid().ToString('N').Substring(0, 12))
New-Item -ItemType Directory -Force -Path $script:ArtifactsDir | Out-Null

$script:EffectiveRunId = if ($RunId) { ConvertTo-SafeRunId $RunId } elseif ($JiraKey) { ConvertTo-SafeRunId $JiraKey } else { ConvertTo-SafeRunId ('orch-' + ($branch -split '/')[-1]) }
$runDir = Get-AiRunDir $script:EffectiveRunId
$script:LiveDir = Join-Path $runDir 'live'
New-Item -ItemType Directory -Force -Path $script:LiveDir | Out-Null
$env:AI_TASK_RUN_ID = $script:EffectiveRunId
Sync-RunState @{
    key            = $(if ($JiraKey) { $JiraKey.ToUpperInvariant() } else { $null })
    repo           = $(if ($Repo) { $Repo } else { $null })
    branch         = $branch
    worktree       = $wt
    profile        = $prof.name
    planner        = $prof.planner
    plannerHelpers = @($prof.plannerHelpers)
    executor       = $prof.executor
    logFile        = $(if ($LogFile) { $LogFile } else { $null })
    workflowStep   = 2
    step           = 'starting'
    status         = 'running'
    startedAt      = (Get-Date).ToUniversalTime().ToString('o')
    activeAgents   = @()
    needsDecision  = [ordered]@{ required = $false; kind = $null; summary = $null; where = $null; actionCommand = $null }
    error          = $null
}
Log-RunEvent -Phase 'orchestrator' -Status 'started' -Message "Started profile '$($prof.name)' on branch '$branch'."

# ---- Step 1: Plan (Read-only) or load approved PlanFile ----
$script:CurrentPlanFile = Join-Path $script:ArtifactsDir 'plan-v1.md'
if ($fullPlan) {
    $planRaw = [IO.File]::ReadAllText($fullPlan, $script:Utf8)
    if ([string]::IsNullOrWhiteSpace($planRaw)) { Complete-Orchestrator $false 'invalid-args' 'Plan file is empty.' 'plan file is empty' }
    $currentPlan = Hide-Secret $planRaw
    [IO.File]::WriteAllText($script:CurrentPlanFile, $currentPlan, $script:Utf8)
    Save-RunPlanCopy -PlanText $currentPlan
    $script:Steps.Add([ordered]@{ phase = 'plan'; role = 'approved-file'; target = $null; model = $null; effort = $null; ok = $true; durationMs = 0; error = $null })
    Log-RunEvent -Phase 'plan' -Status 'ok' -Message "Loaded approved plan from $fullPlan."
}
else {
    $helperNotes = ''
    if (@($prof.plannerHelpers).Count -gt 0 -and $helpersMode -eq 'auto' -and (Test-SmallTask -TaskText $taskText)) {
        $script:SkippedSteps.Add('helpers')
        Log-RunEvent -Phase 'helper-read' -Status 'skipped' -Message 'Small task brief: planner helpers skipped (helpers=auto).'
    }
    else {
        $helperNotes = Invoke-PlannerHelpersPhase -TaskText $taskText -AskPath $askPath -Prof $prof
    }
    $planPrompt = New-PlanPrompt -TaskText $taskText -PlannerTarget $prof.planner.target -VerifyCommand $VerifyCommand -HelperNotes $helperNotes
    $planStep = Invoke-PlannerPhase -PhaseName 'plan' -PromptText $planPrompt -ArtifactName 'plan-v1' -AskPath $askPath -Prof $prof
    if (-not $planStep.ok) {
        Complete-Orchestrator $false 'failed' $planStep.text "planner step failed: $($planStep.error)"
    }
    $currentPlan = $planStep.text
    [IO.File]::WriteAllText($script:CurrentPlanFile, $currentPlan, $script:Utf8)
    Save-RunPlanCopy -PlanText $currentPlan
    if ($StopAfterPlan) {
        Complete-Orchestrator $true 'plan-ready' $currentPlan $null
    }
}

# ---- Steps 2, 3, and 4: Execute -> (Troubleshoot/Re-plan) -> Acceptance ----
$revisionFeedback = ''
$finalSummary = ''

while ($true) {
    $execOutcome = Invoke-ExecuteWithReplanLoop -TaskText $taskText -PlanRef ([ref]$currentPlan) -InitialFeedback $revisionFeedback -AskPath $askPath -WorkerPath $workerPath -Prof $prof
    $snap = Get-WorktreeSnapshot -WorktreePath $wt

    if ($execOutcome.status -ne 'ready') {
        Complete-Orchestrator $false $execOutcome.status $execOutcome.reason $execOutcome.reason $snap.diffStat $snap.changed
    }

    # Acceptance is skipped in 'auto' mode when verification passed (a command was configured and the loop above
    # returned ready) and the diff is small. Never after a REVISE round: the planner asked for that re-check.
    if ($acceptanceMode -eq 'auto' -and $VerifyCommand -and $script:AcceptanceCycles -eq 0 -and (Test-SmallDiff -FileCount $snap.fileCount -LineCount $snap.lineCount)) {
        $script:SkippedSteps.Add('acceptance')
        $skipNote = "Planner acceptance skipped (acceptance=auto): verification passed, $($snap.fileCount) file(s), $($snap.lineCount) changed line(s)."
        $script:Steps.Add([ordered]@{ phase = 'acceptance'; role = 'planner'; target = $prof.planner.target; model = $prof.planner.model; effort = $null; ok = $true; skipped = $true; durationMs = 0; error = $null })
        Log-RunEvent -Phase 'acceptance' -Status 'skipped' -Message $skipNote
        $commitSha = $null
        if ($Commit) {
            try { $commitSha = Invoke-CommitChanges -WorktreePath $wt -Message $CommitMessage }
            catch { Complete-Orchestrator $false 'commit-failed' $_.Exception.Message 'commit step failed' $snap.diffStat $snap.changed }
        }
        Complete-Orchestrator $true 'accepted' $skipNote $null $snap.diffStat $snap.changed $commitSha
    }

    # Step 4: Acceptance (Read-only Planner)
    $script:AcceptanceCycles++
    $acceptPrompt = New-AcceptancePrompt -TaskText $taskText -CurrentPlan $currentPlan -DiffSummary $snap.summary -VerifySummary $execOutcome.verify -ExecutorReply $execOutcome.reply -PlannerTarget $prof.planner.target
    $accept = Invoke-PlannerPhase -PhaseName 'acceptance' -PromptText $acceptPrompt -ArtifactName "acceptance-$($script:AcceptanceCycles)" -AskPath $askPath -Prof $prof
    if (-not $accept.ok) {
        Complete-Orchestrator $false 'failed' $accept.text "acceptance step failed: $($accept.error)" $snap.diffStat $snap.changed
    }

    $verdict = Parse-PlannerVerdict -Text $accept.text -Phase 'acceptance'
    if ($verdict -eq 'ACCEPT') {
        $finalSummary = $accept.text
        $commitSha = $null
        if ($Commit) {
            try { $commitSha = Invoke-CommitChanges -WorktreePath $wt -Message $CommitMessage }
            catch { Complete-Orchestrator $false 'commit-failed' $_.Exception.Message 'commit step failed' $snap.diffStat $snap.changed }
        }
        Complete-Orchestrator $true 'accepted' $finalSummary $null $snap.diffStat $snap.changed $commitSha
    }

    if ($script:AcceptanceCycles -gt $prof.limits.maxAcceptanceRetries) {
        Complete-Orchestrator $false 'needs-review' $accept.text "acceptance still requested revisions after $($script:AcceptanceCycles) check(s)" $snap.diffStat $snap.changed
    }

    $revisionFeedback = "Planner Acceptance requested revisions:`n$($accept.text)"
}
