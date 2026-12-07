# Advisory activity log that records every Read, Search (Grep/Glob), Write (Edit/Write), Invoke (Agent/cross-AI),
# and Shell tool call in real time to %LOCALAPPDATA%\AiKit\runs\<runId>\activity.jsonl (override: AI_RUNS_DIR).
# - pre-tool-hook.ps1 calls it after the guards with the verdict: 'blocked' writes one single record; 'allowed' writes
#   a start record and a start-state file that post-tool-activity-hook.ps1 closes with durationMs and status.
# - Never blocks any tool call (ExitCode = 0 on normal path; fail-open on errors).
# - Never stores file contents or secrets (only path/pattern/command head, masked via Hide-Secret).
# - Keep compatible with Windows PowerShell 5.1 (invoked by pre-tool-hook.ps1).

. (Join-Path $PSScriptRoot 'shell-audit-hook.ps1')          # Hide-Secret
. (Join-Path $PSScriptRoot '..\tools\lib\RunState.ps1')    # Add-AiToolActivity, Get-ActiveAiRun, ConvertTo-SafeRunId
. (Join-Path $PSScriptRoot '..\tools\lib\RunRouting.ps1')  # Resolve-RunRoute

$script:CallStateMaxAgeMinutes = 60
$script:CallStatePruneOdds = 50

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
    param([string]$HintPath, [string]$Cwd, [string]$SessionId = '')
    if (Get-Command Resolve-RunRoute -ErrorAction SilentlyContinue) {
        return (Resolve-RunRoute -HintPath $HintPath -Cwd $Cwd -SessionId $SessionId)
    }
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

function Get-OptionalProp {
    param($Obj, [string]$Name)
    if ($null -eq $Obj -or -not $Obj.PSObject.Properties[$Name]) { return $null }
    return $Obj.PSObject.Properties[$Name].Value
}

function Get-PayloadString {
    param($Payload, [string]$Name)
    $value = Get-OptionalProp $Payload $Name
    if ($null -eq $value) { return $null }
    return [string]$value
}

# Returns the payload when it names a tool; $null for an empty or unrelated payload. Malformed JSON throws.
function ConvertFrom-ActivityPayload {
    param([string]$RawJson)
    if ([string]::IsNullOrWhiteSpace($RawJson)) { return $null }
    $payload = $RawJson.TrimStart([char]0xFEFF) | ConvertFrom-Json
    if (-not $payload -or -not $payload.PSObject.Properties['tool_name']) { return $null }
    return $payload
}

# Claude sends tool_use_id; a payload without one gets a fresh id, so its end record cannot be linked.
function Get-ActivityCallId {
    param($Payload)
    $raw = Get-PayloadString $Payload 'tool_use_id'
    if ([string]::IsNullOrWhiteSpace($raw)) { $raw = Get-PayloadString $Payload 'call_id' }
    if ([string]::IsNullOrWhiteSpace($raw)) { return [guid]::NewGuid().ToString('N') }
    $safe = $raw -replace '[^A-Za-z0-9._-]', '-'
    return $safe.Substring(0, [Math]::Min($safe.Length, 120))
}

function New-ActivityBase {
    param($Payload, $Entry, [string]$RunId, [string]$CallId)
    $aiName = if ($env:AI_CALLER) { $env:AI_CALLER } else { 'claude' }
    $agentRole = if ($env:AI_AGENT_ROLE) { $env:AI_AGENT_ROLE } else { $null }
    $model = if ($env:AI_MODEL) { $env:AI_MODEL } else { $null }
    return @{
        runId     = $RunId
        callId    = $CallId
        ai        = $aiName
        agentRole = $agentRole
        model     = $model
        sessionId = Get-PayloadString $Payload 'session_id'
        category  = $Entry.category
        tool      = $Entry.tool
        target    = $Entry.target
        detail    = $Entry.detail
    }
}

# Passes only the fields that the loaded Add-AiToolActivity accepts, so this hook works before and after RunState gains them.
function Add-ActivityRecord {
    param([hashtable]$Base, [hashtable]$Extra)
    $record = @{}
    foreach ($key in $Base.Keys) { $record[$key] = $Base[$key] }
    foreach ($key in $Extra.Keys) { $record[$key] = $Extra[$key] }
    $supported = @((Get-Command Add-AiToolActivity).Parameters.Keys)
    $splat = @{}
    foreach ($key in $record.Keys) {
        if ($supported -contains $key) { $splat[$key] = $record[$key] }
    }
    Add-AiToolActivity @splat
}

function Get-CallStateDir {
    if ($env:AI_TOOL_CALLS_TEMP) { return $env:AI_TOOL_CALLS_TEMP }
    return Join-Path ([IO.Path]::GetTempPath()) 'aikit-tool-calls'
}

function Get-CallStatePath {
    param([string]$CallId)
    return Join-Path (Get-CallStateDir) ($CallId + '.json')
}

function Save-CallStart {
    param([string]$CallId, [hashtable]$State)
    $dir = Get-CallStateDir
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
    $json = $State | ConvertTo-Json -Compress
    $utf8NoBom = New-Object -TypeName Text.UTF8Encoding -ArgumentList $false
    [IO.File]::WriteAllText((Get-CallStatePath $CallId), $json, $utf8NoBom)
}

# Reads and deletes the start-state file of a call; $null when the call never started.
function Read-CallStart {
    param([string]$CallId)
    $path = Get-CallStatePath $CallId
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return $null }
    try { return [IO.File]::ReadAllText($path) | ConvertFrom-Json }
    finally { Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue }
}

function Remove-StaleCallStates {
    $dir = Get-CallStateDir
    if (-not (Test-Path -LiteralPath $dir)) { return }
    $cutoff = (Get-Date).AddMinutes(-$script:CallStateMaxAgeMinutes)
    Get-ChildItem -LiteralPath $dir -Filter '*.json' -File |
        Where-Object { $_.LastWriteTime -lt $cutoff } |
        Remove-Item -Force -ErrorAction SilentlyContinue
}

# About one call in 50 sweeps the folder, so the hook does not scan it on every call.
function Invoke-OpportunisticPrune {
    if ((Get-Random -Maximum $script:CallStatePruneOdds) -eq 0) { Remove-StaleCallStates }
}

function Add-BlockedActivity {
    param([hashtable]$Base, [string]$BlockReason)
    $reason = if ($BlockReason) { "blocked: $BlockReason" } else { 'blocked' }
    $detail = Limit-ActivityText -Text ((@($reason, $Base.detail) | Where-Object { $_ }) -join ' | ') -Max 140
    Add-ActivityRecord -Base $Base -Extra @{ detail = $detail; phase = 'single'; verdict = 'blocked'; status = 'blocked'; source = 'hook' }
}

function Add-AllowedActivity {
    param([hashtable]$Base)
    Add-ActivityRecord -Base $Base -Extra @{ phase = 'start'; verdict = 'allowed'; status = 'running'; source = 'hook' }
    $state = @{
        startTicks = [DateTime]::UtcNow.Ticks
        runId      = $Base.runId
        category   = $Base.category
        tool       = $Base.tool
        target     = $Base.target
        sessionId  = $Base.sessionId
        ai         = $Base.ai
        agentRole  = $Base.agentRole
        model      = $Base.model
    }
    Save-CallStart -CallId $Base.callId -State $state
    Invoke-OpportunisticPrune
}

# Verdict 'blocked' records a single blocked call; 'allowed' starts a call that the post hook ends.
function Invoke-ToolActivityLog {
    param([string]$RawJson, [string]$Verdict = 'allowed', [string]$BlockReason = '')
    try {
        $payload = ConvertFrom-ActivityPayload $RawJson
        if (-not $payload) { return @{ ExitCode = 0; StdOut = ''; StdErr = '' } }
        $entry = ConvertTo-ActivityEntry -Payload $payload
        $cwd = [string](Get-PayloadString $payload 'cwd')
        $sessionId = [string](Get-PayloadString $payload 'session_id')
        $runId = Resolve-ActivityRunId -HintPath $entry.hintPath -Cwd $cwd -SessionId $sessionId
        $base = New-ActivityBase -Payload $payload -Entry $entry -RunId $runId -CallId (Get-ActivityCallId $payload)
        if ($Verdict -eq 'blocked') { Add-BlockedActivity -Base $base -BlockReason $BlockReason }
        else { Add-AllowedActivity -Base $base }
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
