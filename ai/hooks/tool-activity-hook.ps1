# Advisory PreToolUse hook that records every Read, Search (Grep/Glob), Write (Edit/Write), Invoke (Agent/cross-AI),
# and Shell tool call in real time to %LOCALAPPDATA%\AiKit\runs\<runId>\activity.jsonl (override: AI_RUNS_DIR).
# - Never blocks any tool call (ExitCode = 0 on normal path; fail-open on errors).
# - Never stores file contents or secrets (only path/pattern/command head, masked via Hide-Secret).
# - Keep compatible with Windows PowerShell 5.1 (invoked by pre-tool-hook.ps1).

. (Join-Path $PSScriptRoot 'shell-audit-hook.ps1')          # Hide-Secret
. (Join-Path $PSScriptRoot '..\tools\lib\RunState.ps1')    # Add-AiToolActivity, Get-ActiveAiRun

function Get-ToolInputProp {
    param($InputObj, [string[]]$Names)
    if ($null -eq $InputObj) { return '' }
    foreach ($n in $Names) {
        $p = $InputObj.PSObject.Properties[$n]
        if ($p -and $null -ne $p.Value -and -not [string]::IsNullOrWhiteSpace([string]$p.Value)) {
            return [string]$p.Value
        }
    }
    return ''
}

function Limit-ActivityText {
    param([string]$Text, [int]$Max = 180)
    if ([string]::IsNullOrEmpty($Text)) { return '' }
    $oneLine = ($Text -replace '[\r\n]+', ' ').Trim()
    $masked = Hide-Secret $oneLine
    if ($masked.Length -le $Max) { return $masked }
    return $masked.Substring(0, $Max - 3) + '...'
}

function Test-PathInsideDir {
    param([string]$Path, [string]$Dir)
    if ([string]::IsNullOrWhiteSpace($Path) -or [string]::IsNullOrWhiteSpace($Dir)) { return $false }
    $p = ($Path.Trim() -replace '/', '\').TrimEnd('\').ToLowerInvariant()
    $d = ($Dir.Trim() -replace '/', '\').TrimEnd('\').ToLowerInvariant()
    if (-not $d) { return $false }
    return ($p -eq $d) -or $p.StartsWith($d + '\')
}

function Resolve-ActivityRunId {
    param([string]$HintPath, [string]$Cwd)
    if ($env:AI_TASK_RUN_ID) { return (ConvertTo-SafeRunId $env:AI_TASK_RUN_ID) }
    foreach ($candidate in @($HintPath, $Cwd)) {
        if ([string]::IsNullOrEmpty($candidate)) { continue }
        # Prefer Jira keys inside task worktrees (wt-<Repo>/<key>...) or jira-tasks logs (jt-<repo>/<key>/).
        $m = [regex]::Match($candidate, '(?i)(?:wt-[^\\/]+[\\/]|jt-[^\\/]+[\\/])([a-z]{2,10}-\d{2,6})(?:$|[\\/._-])')
        if ($m.Success) { return $m.Groups[1].Value.ToLowerInvariant() }
    }
    # The active run only owns calls made inside its own worktree; anything else is an unrelated session.
    $active = Get-ActiveAiRun
    if ($active -and $active.runId -and $active.PSObject.Properties['worktree'] -and -not [string]::IsNullOrWhiteSpace([string]$active.worktree)) {
        foreach ($candidate in @($Cwd, $HintPath)) {
            if (Test-PathInsideDir -Path $candidate -Dir ([string]$active.worktree)) { return [string]$active.runId }
        }
    }
    return '_session'
}

function ConvertTo-ActivityEntry {
    param($Payload)
    $tool = if ($Payload.PSObject.Properties['tool_name']) { [string]$Payload.tool_name } else { '' }
    $inp = if ($Payload.PSObject.Properties['tool_input']) { $Payload.tool_input } else { $null }
    $category = 'tool'
    $target = ''
    $detail = ''

    switch ($tool) {
        'Read' {
            $category = 'read'
            $target = Get-ToolInputProp $inp @('file_path', 'path')
            $off = Get-ToolInputProp $inp @('offset')
            $lim = Get-ToolInputProp $inp @('limit')
            if ($off -or $lim) { $detail = "offset=$off limit=$lim" }
        }
        'Grep' {
            $category = 'search'
            $pat = Get-ToolInputProp $inp @('pattern')
            $p = Get-ToolInputProp $inp @('path')
            $target = if ($p) { $p } else { '.' }
            $detail = "pattern=$pat"
        }
        'Glob' {
            $category = 'search'
            $pat = Get-ToolInputProp $inp @('pattern')
            $p = Get-ToolInputProp $inp @('path')
            $target = if ($p) { $p } else { '.' }
            $detail = "glob=$pat"
        }
        { $_ -in 'Edit', 'Write', 'NotebookEdit' } {
            $category = 'write'
            $target = Get-ToolInputProp $inp @('file_path', 'notebook_path', 'path')
        }
        { $_ -in 'Agent', 'Task' } {
            $category = 'invoke'
            $sub = Get-ToolInputProp $inp @('subagent_type', 'name')
            $desc = Get-ToolInputProp $inp @('description')
            $target = if ($sub) { $sub } else { 'subagent' }
            $detail = $desc
        }
        { $_ -in 'Bash', 'PowerShell', 'Monitor', 'mcp__terminal__run_in_terminal' } {
            $cmd = Get-ToolInputProp $inp @('command', 'cmd')
            if ($cmd -match '(?i)(ask-ai\.ps1|Invoke-AiWorker|Invoke-AiOrchestrator|Invoke-JiraOrchestrator|Invoke-Gateway)') {
                $category = 'invoke'
            }
            else {
                $category = 'shell'
            }
            $target = $cmd
            $detail = Get-ToolInputProp $inp @('description')
        }
        default {
            $category = 'tool'
            $target = Get-ToolInputProp $inp @('file_path', 'path', 'url', 'query', 'command')
        }
    }

    return [ordered]@{
        tool     = $tool
        category = $category
        target   = Limit-ActivityText -Text $target -Max 180
        detail   = Limit-ActivityText -Text $detail -Max 140
        hintPath = $target
    }
}

function Invoke-ToolActivityLog {
    param([string]$RawJson)
    try {
        if ([string]::IsNullOrWhiteSpace($RawJson)) { return @{ ExitCode = 0; StdOut = ''; StdErr = '' } }
        $payload = $RawJson.TrimStart([char]0xFEFF) | ConvertFrom-Json
        if (-not $payload -or -not $payload.PSObject.Properties['tool_name']) {
            return @{ ExitCode = 0; StdOut = ''; StdErr = '' }
        }
        $entry = ConvertTo-ActivityEntry -Payload $payload
        $cwd = if ($payload.PSObject.Properties['cwd']) { [string]$payload.cwd } else { '' }
        $sessionId = if ($payload.PSObject.Properties['session_id']) { [string]$payload.session_id } else { $null }
        $runId = Resolve-ActivityRunId -HintPath $entry.hintPath -Cwd $cwd
        $aiName = if ($env:AI_CALLER) { $env:AI_CALLER } else { 'claude' }
        $agentRole = if ($env:AI_AGENT_ROLE) { $env:AI_AGENT_ROLE } else { $null }
        $model = if ($env:AI_MODEL) { $env:AI_MODEL } else { $null }
        Add-AiToolActivity -RunId $runId -Ai $aiName -Category $entry.category -Tool $entry.tool -Target $entry.target -Detail $entry.detail -SessionId $sessionId -AgentRole $agentRole -Model $model
        return @{ ExitCode = 0; StdOut = ''; StdErr = '' }
    }
    catch {
        return @{ ExitCode = 1; StdOut = ''; StdErr = "[tool-activity] non-blocking log failure: $($_.Exception.Message)" }
    }
}

if ($MyInvocation.InvocationName -ne '.') {
    $res = Invoke-ToolActivityLog -RawJson ([Console]::In.ReadToEnd())
    if ($res.StdErr) { [Console]::Error.WriteLine($res.StdErr) }
    exit 0
}
