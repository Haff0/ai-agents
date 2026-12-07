# Shared run-state, timeline event, and real-time tool-activity store for Jira tasks and Orchestrator runs.
# Storage root: $env:AI_RUNS_DIR or %LOCALAPPDATA%\AiKit\runs\<runId>\
#   - state.json      : atomic snapshot of current workflow step, parallel active agents, needsDecision, summary
#   - events.jsonl    : append-only phase milestones
#   - activity.jsonl  : append-only real-time tool calls (read, search, write, invoke, shell)
#   - plan.md         : copy of the latest plan for direct viewing in the dashboard
#   - live\*.log      : live stdout/stderr streams of child AI CLIs and verify commands
# The runs dashboard (ai/tools/runs-dashboard, start it with scripts/Start-RunsDashboard.ps1) reads this folder; the
# formats are defined by its schema/ folder. The AgentGateway no longer serves these files.
# Keep compatible with both Windows PowerShell 5.1 (PreToolUse hook) and PowerShell 7+.

$script:RunStateUtf8 = New-Object System.Text.UTF8Encoding($false)

function Get-AiRunsRoot {
    if ($env:AI_RUNS_DIR) { return $env:AI_RUNS_DIR }
    $base = if ($env:LOCALAPPDATA) { $env:LOCALAPPDATA } else { [IO.Path]::GetTempPath() }
    return (Join-Path $base 'AiKit\runs')
}

function ConvertTo-SafeRunId {
    param([string]$RunId)
    if ([string]::IsNullOrWhiteSpace($RunId)) { return '_session' }
    $clean = ($RunId.Trim().ToLowerInvariant() -replace '[^a-z0-9._-]', '-')
    if ([string]::IsNullOrWhiteSpace($clean) -or $clean -eq '.' -or $clean -eq '..') { return '_session' }
    if ($clean.Length -gt 80) { $clean = $clean.Substring(0, 80) }
    return $clean
}

function Get-AiRunDir {
    param([string]$RunId)
    $safe = ConvertTo-SafeRunId $RunId
    $dir = Join-Path (Get-AiRunsRoot) $safe
    if (-not (Test-Path -LiteralPath $dir)) {
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
    }
    return $dir
}

function Write-Utf8Atomic {
    param([string]$Path, [string]$Content)
    $parent = Split-Path -Parent $Path
    if ($parent -and -not (Test-Path -LiteralPath $parent)) {
        New-Item -ItemType Directory -Force -Path $parent | Out-Null
    }
    $tmp = $Path + '.tmp.' + [guid]::NewGuid().ToString('N').Substring(0, 8)
    try {
        [IO.File]::WriteAllText($tmp, $Content, $script:RunStateUtf8)
        if (Test-Path -LiteralPath $Path) {
            [IO.File]::Replace($tmp, $Path, $null)
        }
        else {
            [IO.File]::Move($tmp, $Path)
        }
    }
    catch {
        try { [IO.File]::WriteAllText($Path, $Content, $script:RunStateUtf8) } catch { }
    }
    finally {
        if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue }
    }
}

function Append-JsonlLine {
    param([string]$Path, $Record)
    $parent = Split-Path -Parent $Path
    if ($parent -and -not (Test-Path -LiteralPath $parent)) {
        New-Item -ItemType Directory -Force -Path $parent | Out-Null
    }
    $line = ($Record | ConvertTo-Json -Compress -Depth 8) + "`n"
    for ($attempt = 0; $attempt -lt 6; $attempt++) {
        try {
            [IO.File]::AppendAllText($Path, $line, $script:RunStateUtf8)
            return
        }
        catch {
            Start-Sleep -Milliseconds 15
        }
    }
}

# Per-run lock for read-modify-write of state.json. Named mutex, works on Windows PowerShell 5.1 and PowerShell 7.
# Waits at most $TimeoutMs; when the lock cannot be obtained the caller still writes (fail open, never blocks a hook).
# Returns a token for Exit-AiRunLock (never throws).
function Enter-AiRunLock {
    param([string]$RunId, [int]$TimeoutMs = 2000)
    $mutex = $null
    $held = $false
    try {
        $mutex = New-Object System.Threading.Mutex($false, ('Local\AiKitRunState-' + (ConvertTo-SafeRunId $RunId)))
        try { $held = $mutex.WaitOne($TimeoutMs) }
        catch [System.Threading.AbandonedMutexException] { $held = $true }
    }
    catch { }
    return @{ Mutex = $mutex; Held = $held }
}

function Exit-AiRunLock {
    param($Lock)
    if (-not $Lock -or -not $Lock.Mutex) { return }
    try { if ($Lock.Held) { $Lock.Mutex.ReleaseMutex() } } catch { }
    try { $Lock.Mutex.Dispose() } catch { }
}

function Set-ActiveAiRun {
    param([string]$RunId, [string]$Key = '', [string]$Repo = '', [string]$Worktree = '')
    $root = Get-AiRunsRoot
    if (-not (Test-Path -LiteralPath $root)) { New-Item -ItemType Directory -Force -Path $root | Out-Null }
    $rec = [ordered]@{
        runId     = ConvertTo-SafeRunId $RunId
        key       = $Key
        repo      = $Repo
        worktree  = $Worktree
        updatedAt = (Get-Date).ToUniversalTime().ToString('o')
    }
    Write-Utf8Atomic -Path (Join-Path $root '_active.json') -Content ($rec | ConvertTo-Json -Depth 4)
}

function Get-ActiveAiRun {
    param([int]$MaxAgeHours = 12)
    $path = Join-Path (Get-AiRunsRoot) '_active.json'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return $null }
    try {
        $doc = [IO.File]::ReadAllText($path, $script:RunStateUtf8) | ConvertFrom-Json
        if (-not $doc -or -not $doc.runId) { return $null }
        if ($doc.updatedAt) {
            $age = (Get-Date).ToUniversalTime() - ([DateTimeOffset]::Parse([string]$doc.updatedAt)).UtcDateTime
            if ($age.TotalHours -gt $MaxAgeHours) { return $null }
        }
        return $doc
    }
    catch { return $null }
}

function Get-RunStateObject {
    param([string]$RunId)
    $dir = Get-AiRunDir $RunId
    $path = Join-Path $dir 'state.json'
    if (Test-Path -LiteralPath $path -PathType Leaf) {
        try {
            $raw = [IO.File]::ReadAllText($path, $script:RunStateUtf8)
            $obj = $raw | ConvertFrom-Json
            if ($obj) {
                $map = [ordered]@{}
                foreach ($p in $obj.PSObject.Properties) { $map[$p.Name] = $p.Value }
                if (-not $map.Contains('schemaVersion') -or $null -eq $map['schemaVersion']) { $map['schemaVersion'] = 1 }
                return $map
            }
        }
        catch { }
    }
    $now = (Get-Date).ToUniversalTime().ToString('o')
    return [ordered]@{
        schemaVersion    = 1
        runId            = ConvertTo-SafeRunId $RunId
        key              = $null
        repo             = $null
        branch           = $null
        worktree         = $null
        profile          = $null
        workflowStep     = 1
        step             = 'intake'
        status           = 'running'
        startedAt        = $now
        updatedAt        = $now
        replanCycles     = 0
        acceptanceCycles = 0
        activityCount    = 0
        lastActivity     = $null
        planner          = $null
        plannerHelpers   = @()
        executor         = $null
        activeAgents     = @()
        needsDecision    = [ordered]@{ required = $false; kind = $null; summary = $null; where = $null; actionCommand = $null }
        planFile         = $null
        logFile          = $null
        summary          = $null
        error            = $null
    }
}

function Update-AiRunState {
    param([string]$RunId, [hashtable]$Patch)
    $dir = Get-AiRunDir $RunId
    $lock = Enter-AiRunLock -RunId $RunId
    try {
        $state = Get-RunStateObject -RunId $RunId
        foreach ($k in $Patch.Keys) { $state[$k] = $Patch[$k] }
        $state['runId'] = ConvertTo-SafeRunId $RunId
        $state['updatedAt'] = (Get-Date).ToUniversalTime().ToString('o')
        Write-Utf8Atomic -Path (Join-Path $dir 'state.json') -Content ($state | ConvertTo-Json -Depth 10)
    }
    finally { Exit-AiRunLock $lock }
    return $state
}

function Add-AiRunEvent {
    param(
        [string]$RunId,
        [string]$Phase,
        [string]$Status,
        [string]$Message,
        [string]$Agent = $null,
        [string]$Model = $null,
        [Nullable[int]]$DurationMs = $null,
        [string]$LiveLog = $null,
        [string]$AgentRole = $null
    )
    $dir = Get-AiRunDir $RunId
    $rec = [ordered]@{
        ts         = (Get-Date).ToUniversalTime().ToString('o')
        phase      = $Phase
        status     = $Status
        agent      = $Agent
        agentRole  = $(if ([string]::IsNullOrEmpty($AgentRole)) { $null } else { $AgentRole })
        model      = $Model
        durationMs = $DurationMs
        liveLog    = $LiveLog
        message    = $Message
    }
    Append-JsonlLine -Path (Join-Path $dir 'events.jsonl') -Record $rec
}

function Limit-ActivityText {
    param([string]$Value, [int]$MaxLength)
    if ([string]::IsNullOrEmpty($Value)) { return $Value }
    if ($Value.Length -le $MaxLength) { return $Value }
    return $Value.Substring(0, $MaxLength)
}

function Send-AiActivityIngest {
    param([string]$Url, [string]$RunId, [System.Collections.IDictionary]$Record)
    if ([string]::IsNullOrWhiteSpace($Url)) { return $false }
    $payload = [ordered]@{ runId = (ConvertTo-SafeRunId $RunId) }
    foreach ($k in $Record.Keys) { $payload[$k] = $Record[$k] }
    $resp = $null
    try {
        $req = [System.Net.HttpWebRequest]([System.Net.WebRequest]::Create($Url))
        $req.Method = 'POST'
        $req.ContentType = 'application/json; charset=utf-8'
        $req.Timeout = 150
        $req.ReadWriteTimeout = 150
        $req.AllowAutoRedirect = $false
        $req.Proxy = $null
        if ($env:RUNS_DASHBOARD_TOKEN) {
            $req.Headers['Authorization'] = "Bearer $($env:RUNS_DASHBOARD_TOKEN)"
        }
        $bytes = $script:RunStateUtf8.GetBytes(($payload | ConvertTo-Json -Compress -Depth 8))
        $req.ContentLength = $bytes.Length
        $stream = $req.GetRequestStream()
        try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
        $resp = [System.Net.HttpWebResponse]$req.GetResponse()
        return ([int]$resp.StatusCode -eq 200)
    }
    catch { return $false }
    finally { if ($resp) { $resp.Dispose() } }
}

function Add-AiToolActivity {
    param(
        [string]$RunId,
        [string]$Ai,
        [string]$Category,
        [string]$Tool,
        [string]$Target,
        [string]$Detail = '',
        [string]$SessionId = $null,
        [string]$AgentRole = $null,
        [string]$Model = $null,
        [string]$CallId = $null,
        [string]$Phase = $null,
        [string]$Verdict = $null,
        [string]$Status = $null,
        [Nullable[int]]$DurationMs = $null,
        [Nullable[int]]$ExitCode = $null,
        [string]$Source = $null
    )
    $rec = [ordered]@{
        ts         = (Get-Date).ToUniversalTime().ToString('o')
        ai         = $(if ($Ai) { $Ai } else { 'unknown' })
        agentRole  = $(if ([string]::IsNullOrEmpty($AgentRole)) { $null } else { $AgentRole })
        model      = $(if ([string]::IsNullOrEmpty($Model)) { $null } else { $Model })
        category   = $Category
        tool       = $Tool
        target     = $(if ($null -eq $Target) { '' } else { Limit-ActivityText $Target 200 })
        detail     = $(if ($null -eq $Detail) { $null } else { Limit-ActivityText $Detail 160 })
        sessionId  = $SessionId
        callId     = $(if ([string]::IsNullOrEmpty($CallId)) { $null } else { Limit-ActivityText $CallId 120 })
        phase      = $(if ([string]::IsNullOrEmpty($Phase)) { $null } else { $Phase })
        verdict    = $(if ([string]::IsNullOrEmpty($Verdict)) { $null } else { $Verdict })
        status     = $(if ([string]::IsNullOrEmpty($Status)) { $null } else { $Status })
        durationMs = $(if ($null -ne $DurationMs -and $DurationMs -lt 0) { 0 } else { $DurationMs })
        exitCode   = $ExitCode
        source     = $(if ([string]::IsNullOrEmpty($Source)) { $null } else { $Source })
    }
    if (Send-AiActivityIngest -Url $env:AI_RUNS_INGEST_URL -RunId $RunId -Record $rec) { return }
    $dir = Get-AiRunDir $RunId
    Append-JsonlLine -Path (Join-Path $dir 'activity.jsonl') -Record $rec
}
