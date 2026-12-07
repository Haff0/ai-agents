# Fail-open activity writer shared by workspace gateways. Never writes to pipeline or console streams.
function Get-GatewayAi {
    if ($env:AI_CALLER) { return $env:AI_CALLER }
    if ($env:ANTIGRAVITY_CONVERSATION_ID) { return 'agy' }
    if ($env:CODEX_THREAD_ID -or $env:CODEX_CI) { return 'codex' }
    if ($env:CURSOR_AGENT) { return 'cursor' }
    if ($env:COPILOT_CLI) { return 'copilot' }
    if ($env:OPENCODE) { return 'opencode' }
    if ($env:CLAUDECODE) { return 'claude' }
    return 'cli'
}

function Get-GatewayRunIdFromPath {
    param([string[]]$Paths)
    foreach ($candidate in $Paths) {
        $match = [regex]::Match([string]$candidate, '(?i)(?:wt-[^\\/]+[\\/])([a-z]{2,10}-\d{2,6})(?:$|[\\/._-])')
        if ($match.Success) { return $match.Groups[1].Value.ToLowerInvariant() }
    }
    return $null
}

function Get-GatewayActiveRunId {
    param([string[]]$Paths)
    if (-not (Test-Path -LiteralPath (Join-Path (Get-AiRunsRoot) '_active.json'))) { return $null }
    $active = Get-ActiveAiRun
    if (-not ($active -and $active.runId -and $active.worktree)) { return $null }
    $worktree = ([string]$active.worktree).TrimEnd('\', '/')
    foreach ($candidate in $Paths) {
        if (-not $candidate) { continue }
        $path = [string]$candidate
        if ($path.Equals($worktree, [StringComparison]::OrdinalIgnoreCase) -or $path.StartsWith(($worktree + [IO.Path]::DirectorySeparatorChar), [StringComparison]::OrdinalIgnoreCase)) { return [string]$active.runId }
    }
    return $null
}

function Resolve-GatewayRunId {
    param([string]$Cwd, [string]$HintPath)
    if ($env:AI_TASK_RUN_ID) { return $env:AI_TASK_RUN_ID }
    $routing = Join-Path $PSScriptRoot 'RunRouting.ps1'
    if (Test-Path -LiteralPath $routing) { . $routing }
    if (Get-Command Resolve-RunRoute -ErrorAction SilentlyContinue) {
        try {
            $route = Resolve-RunRoute -HintPath $HintPath -Cwd $Cwd
            if ($route -is [string] -and $route) { return $route }
            if ($route -and $route.PSObject.Properties['runId']) { return [string]$route.runId }
        } catch { }
    }
    $paths = @($HintPath, $Cwd)
    $runId = Get-GatewayRunIdFromPath -Paths $paths
    if ($runId) { return $runId }
    $runId = Get-GatewayActiveRunId -Paths @($Cwd, $HintPath)
    if ($runId) { return $runId }
    return '_session'
}

function Get-GatewayActivityArguments {
    param($Activity)
    $parameters = (Get-Command Add-AiToolActivity -ErrorAction Stop).Parameters
    $arguments = @{ RunId = $Activity.RunId; Ai = $Activity.Ai; Category = $Activity.Category; Tool = $Activity.Tool; Target = (Hide-Secret $Activity.Target); Detail = (Hide-Secret $Activity.Detail) }
    foreach ($name in @('Verdict', 'Status', 'DurationMs', 'ExitCode', 'Source')) {
        if (-not $parameters.ContainsKey($name)) { continue }
        $value = switch ($name) {
            Verdict { $Activity.Verdict }
            Status { $Activity.Status }
            DurationMs { $(if ($null -ne $Activity.DurationMs) { [int]$Activity.DurationMs } else { $null }) }
            ExitCode { $(if ($null -ne $Activity.ExitCode) { [int]$Activity.ExitCode } else { $null }) }
            Source { 'gateway' }
        }
        if ($null -ne $value) { $arguments[$name] = $value }
    }
    return $arguments
}

function Write-GatewayActivity {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Category, [Parameter(Mandatory)][string]$Tool,
        [string]$Target = '', [string]$Detail = '', [string]$Verdict = 'allowed', [string]$Status = 'ok',
        $DurationMs = $null, $ExitCode = $null, [string]$Cwd = '', [string]$HintPath = ''
    )
    if ($env:AI_SKIP_ACTIVITY -eq '1') { return }
    if (($env:AI_HOOK_LOGGED -eq '1' -or ($env:CLAUDECODE -and -not $env:AI_CALLER)) -and $Verdict -ne 'blocked') { return }
    try {
        $workspace = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
        if (-not (Get-Command Hide-Secret -CommandType Function -ErrorAction SilentlyContinue)) { . (Join-Path $workspace 'ai/hooks/shell-audit-hook.ps1') }
        if (-not (Get-Command Add-AiToolActivity -CommandType Function -ErrorAction SilentlyContinue)) { . (Join-Path $PSScriptRoot 'RunState.ps1') }
        $runId = Resolve-GatewayRunId -Cwd $Cwd -HintPath $HintPath
        $activity = @{ RunId = $runId; Ai = (Get-GatewayAi); Category = $Category; Tool = $Tool; Target = $Target; Detail = $Detail; Verdict = $Verdict; Status = $Status; DurationMs = $DurationMs; ExitCode = $ExitCode }
        $arguments = Get-GatewayActivityArguments -Activity $activity
        Add-AiToolActivity @arguments
    }
    catch { }
}
