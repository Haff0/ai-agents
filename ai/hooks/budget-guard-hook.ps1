# Turn budget (time and tokens) for Claude Code sessions. A turn starts at each prompt the user sends.
# - UserPromptSubmit (run this file directly): starts the budget of the turn. The limits come from a line such as
#   "budget: 20m 300k" or "budget: off" in the prompt, else from `budget` in ai/project.json ({ minutes, tokens }; 0 = no limit).
#   Units: m, min, h for time; k for thousands of tokens. The state goes to %LOCALAPPDATA%\AiKit\budget\<session>.json and
#   the model is told the budget as context.
# - PreToolUse (through pre-tool-hook.ps1, Invoke-BudgetGuard): warns the model once at 80% and once when the turn is over
#   time or over tokens. It never blocks a tool call. The next prompt starts a new budget.
# Tokens = new tokens of the turn: input + cache write + output of each model call (one per message id) in the main transcript
# and the subagent transcripts of the session. Cache reads are not counted: they are re-reads of the same context.
# Keep compatible with Windows PowerShell 5.1.

. (Join-Path $PSScriptRoot 'hook-json.ps1')

function Get-BudgetStateDir {
    if ($env:AI_BUDGET_DIR) { return $env:AI_BUDGET_DIR }
    return Join-Path $env:LOCALAPPDATA 'AiKit\budget'
}

function Get-BudgetStatePath {
    param([string]$Session)
    return Join-Path (Get-BudgetStateDir) (($Session -replace '[^\w\-]', '_') + '.json')
}

# @{ Minutes; Tokens } from ai/project.json, zeros when the key is missing.
function Get-BudgetDefault {
    param([string]$Root)
    $limits = @{ Minutes = 0.0; Tokens = 0L }
    $path = Join-Path $Root 'ai\project.json'
    if (-not (Test-Path -LiteralPath $path)) { return $limits }
    $budget = (Read-HookJson -Path $path).budget
    if ($budget) {
        if ($budget.minutes) { $limits.Minutes = [double]$budget.minutes }
        if ($budget.tokens) { $limits.Tokens = [long]$budget.tokens }
    }
    return $limits
}

# $null when the prompt has no budget line; else @{ Off; Minutes; Tokens } (a value not given stays $null).
function ConvertFrom-BudgetText {
    param([string]$Prompt)
    $m = [regex]::Match([string]$Prompt, '(?im)(?:^|\s)budget\s*[:=]\s*([^\r\n]*)')
    if (-not $m.Success) { return $null }
    $value = $m.Groups[1].Value.Trim()
    if ($value -match '^(?i)off\b') { return @{ Off = $true; Minutes = $null; Tokens = $null } }
    $limits = @{ Off = $false; Minutes = $null; Tokens = $null }
    foreach ($word in ($value -split '[\s,]+')) {
        $n = [regex]::Match($word, '^(?i)(\d+(?:\.\d+)?)(m|min|h|k)$')
        if (-not $n.Success) { break }
        $number = [double]::Parse($n.Groups[1].Value, [Globalization.CultureInfo]::InvariantCulture)
        switch ($n.Groups[2].Value.ToLowerInvariant()) {
            'h' { $limits.Minutes = $number * 60 }
            'k' { $limits.Tokens = [long]($number * 1000) }
            default { $limits.Minutes = $number }
        }
    }
    if ($null -eq $limits.Minutes -and $null -eq $limits.Tokens) { return $null }
    return $limits
}

function Get-SubagentTranscript {
    param([string]$Transcript, [string]$Session)
    $dir = Join-Path (Split-Path -Parent $Transcript) (Join-Path $Session 'subagents')
    if (-not (Test-Path -LiteralPath $dir)) { return @() }
    return @(Get-ChildItem -LiteralPath $dir -Filter '*.jsonl' -File)
}

function Save-BudgetState {
    param([string]$Path, $State)
    $dir = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $dir)) { $null = New-Item -ItemType Directory -Path $dir -Force }
    $temp = "$Path.$PID.tmp"
    [IO.File]::WriteAllText($temp, ($State | ConvertTo-Json -Depth 5 -Compress), (New-Object Text.UTF8Encoding($false)))
    Move-Item -LiteralPath $temp -Destination $Path -Force
}

function ConvertTo-Hashtable {
    param($Object)
    $table = @{}
    if ($null -eq $Object) { return $table }
    foreach ($p in $Object.PSObject.Properties) { $table[$p.Name] = $p.Value }
    return $table
}

function Read-BudgetState {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    $json = [IO.File]::ReadAllText($Path) | ConvertFrom-Json
    return @{
        StartTicks = [long]$json.StartTicks; Minutes = [double]$json.Minutes; Tokens = [long]$json.Tokens
        Transcript = [string]$json.Transcript; Session = [string]$json.Session
        Offsets = (ConvertTo-Hashtable $json.Offsets); Calls = (ConvertTo-Hashtable $json.Calls)
        Warned = [bool]$json.Warned; OverWarned = [bool]$json.OverWarned
    }
}

# Reads the complete lines added to one transcript since Offset; records per message id the largest new-token count.
function Read-TranscriptTail {
    param([string]$Path, [long]$Offset, [hashtable]$Calls)
    $stream = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
    try {
        if ($stream.Length -le $Offset) { return [long]$stream.Length }
        $null = $stream.Seek($Offset, [IO.SeekOrigin]::Begin)
        $bytes = New-Object byte[] ($stream.Length - $Offset)
        $read = 0
        while ($read -lt $bytes.Length) {
            $n = $stream.Read($bytes, $read, $bytes.Length - $read)
            if ($n -le 0) { break }
            $read += $n
        }
    }
    finally { $stream.Dispose() }
    $end = [Array]::LastIndexOf($bytes, [byte]10, $read - 1)
    if ($end -lt 0) { return $Offset }
    $text = [Text.Encoding]::UTF8.GetString($bytes, 0, $end + 1)
    foreach ($line in ($text -split "`n")) {
        if ($line -notlike '*"usage"*' -or $line -notlike '*"assistant"*') { continue }
        try { $entry = $line | ConvertFrom-Json } catch { continue }
        $message = $entry.message
        if ($null -eq $message -or $message.role -ne 'assistant' -or -not $message.id -or $null -eq $message.usage) { continue }
        $u = $message.usage
        $new = [long]$u.input_tokens + [long]$u.cache_creation_input_tokens + [long]$u.output_tokens
        $id = [string]$message.id
        if (-not $Calls.ContainsKey($id) -or [long]$Calls[$id] -lt $new) { $Calls[$id] = $new }
    }
    return $Offset + $end + 1
}

function Update-BudgetUsage {
    param($State)
    $files = @($State.Transcript) + @(Get-SubagentTranscript $State.Transcript $State.Session | Where-Object {
            $_.LastWriteTimeUtc.Ticks -ge $State.StartTicks
        } | ForEach-Object { $_.FullName })
    foreach ($file in $files) {
        if (-not $file -or -not (Test-Path -LiteralPath $file)) { continue }
        $offset = if ($State.Offsets.ContainsKey($file)) { [long]$State.Offsets[$file] } else { 0L }
        $State.Offsets[$file] = Read-TranscriptTail $file $offset $State.Calls
    }
    $total = 0L
    foreach ($value in $State.Calls.Values) { $total += [long]$value }
    return $total
}

function Format-Tokens {
    param([long]$Count)
    return ('{0:N0}k' -f [Math]::Round($Count / 1000.0))
}

function Format-BudgetLimit {
    param([double]$Minutes, [long]$Tokens)
    $parts = @()
    if ($Minutes -gt 0) { $parts += ('{0:0.#} min' -f $Minutes) }
    if ($Tokens -gt 0) { $parts += ('{0} new tokens' -f (Format-Tokens $Tokens)) }
    return $parts -join ', '
}

function Remove-OldBudgetState {
    $dir = Get-BudgetStateDir
    if (-not (Test-Path -LiteralPath $dir)) { return }
    $limit = (Get-Date).AddDays(-7)
    Get-ChildItem -LiteralPath $dir -File | Where-Object { $_.LastWriteTime -lt $limit } | Remove-Item -Force -ErrorAction SilentlyContinue
}

# UserPromptSubmit. Returns @{ ExitCode; StdOut; StdErr }; never blocks the prompt.
function Start-TurnBudget {
    param([string]$RawJson, [string]$Root = (Join-Path $PSScriptRoot '..\..'))
    $result = @{ ExitCode = 0; StdOut = ''; StdErr = '' }
    try {
        $payload = $RawJson.TrimStart([char]0xFEFF) | ConvertFrom-Json
        $session = [string]$payload.session_id
        $transcript = [string]$payload.transcript_path
        if (-not $session -or -not $transcript) { return $result }
        $path = Get-BudgetStatePath $session
        $limits = Get-BudgetDefault $Root
        $asked = ConvertFrom-BudgetText ([string]$payload.prompt)
        if ($asked -and $asked.Off) { $limits = @{ Minutes = 0.0; Tokens = 0L } }
        elseif ($asked) {
            if ($null -ne $asked.Minutes) { $limits.Minutes = $asked.Minutes }
            if ($null -ne $asked.Tokens) { $limits.Tokens = $asked.Tokens }
        }
        Remove-OldBudgetState
        if ($limits.Minutes -le 0 -and $limits.Tokens -le 0) {
            if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
            return $result
        }
        $offsets = @{}
        $files = @($transcript) + @(Get-SubagentTranscript $transcript $session | ForEach-Object { $_.FullName })
        foreach ($file in $files) { if (Test-Path -LiteralPath $file) { $offsets[$file] = (Get-Item -LiteralPath $file).Length } }
        $state = @{
            StartTicks = [DateTime]::UtcNow.Ticks; Minutes = $limits.Minutes; Tokens = $limits.Tokens
            Transcript = $transcript; Session = $session; Offsets = $offsets; Calls = @{}
        }
        Save-BudgetState $path $state
        $text = "Turn budget: $(Format-BudgetLimit $limits.Minutes $limits.Tokens) (new tokens = input + cache write + output, subagents included). " +
            'This is a cost target, not a hard stop: no tool call is blocked. Finish the task, without extra work beyond it.'
        $answer = @{ hookSpecificOutput = @{ hookEventName = 'UserPromptSubmit'; additionalContext = $text } }
        $result.StdOut = $answer | ConvertTo-Json -Compress -Depth 5
    }
    catch { $result.StdErr = "[budget-guard] budget not started: $($_.Exception.Message)" }
    return $result
}

# PreToolUse. Returns @{ ExitCode; StdOut; StdErr }. ExitCode is always 0; StdOut carries at most one warning.
function Invoke-BudgetGuard {
    param([string]$RawJson)
    $result = @{ ExitCode = 0; StdOut = ''; StdErr = '' }
    $payload = $RawJson.TrimStart([char]0xFEFF) | ConvertFrom-Json
    $session = [string]$payload.session_id
    if (-not $session) { return $result }
    $path = Get-BudgetStatePath $session
    $state = Read-BudgetState $path
    if ($null -eq $state) { return $result }
    $used = Update-BudgetUsage $state
    Save-BudgetState $path $state
    $minutes = ([DateTime]::UtcNow.Ticks - $state.StartTicks) / [TimeSpan]::TicksPerMinute
    $overTime = $state.Minutes -gt 0 -and $minutes -ge $state.Minutes
    $overTokens = $state.Tokens -gt 0 -and $used -ge $state.Tokens
    if (-not $overTime -and -not $overTokens) {
        # Soft warning, once per turn, at 80% of either limit: a non-blocking note to the model.
        $share = [Math]::Max($(if ($state.Minutes -gt 0) { $minutes / $state.Minutes } else { 0 }),
            $(if ($state.Tokens -gt 0) { $used / $state.Tokens } else { 0 }))
        if ($share -ge 0.8 -and -not $state.Warned) {
            $state.Warned = $true
            Save-BudgetState $path $state
            $text = ('Turn budget {0:0}% used ({1:0.#} min, {2} new tokens). Start wrapping up: finish the current step, ' -f ($share * 100),
                $minutes, (Format-Tokens $used)) + 'then reply with what is done and what is left.'
            $result.StdOut = @{ hookSpecificOutput = @{ hookEventName = 'PreToolUse'; additionalContext = $text } } | ConvertTo-Json -Compress -Depth 5
        }
        return $result
    }
    if (-not $state.OverWarned) {
        $state.OverWarned = $true
        Save-BudgetState $path $state
        $text = ('Turn budget used up ({0:0.#} of {1} min, {2} of {3} new tokens). Nothing is blocked: finish the current step, ' -f $minutes,
            $(if ($state.Minutes -gt 0) { '{0:0.#}' -f $state.Minutes } else { 'no limit' }), (Format-Tokens $used),
            $(if ($state.Tokens -gt 0) { Format-Tokens $state.Tokens } else { 'no limit' })) +
            'do not start new work, and tell the user the budget was passed.'
        $result.StdOut = @{ hookSpecificOutput = @{ hookEventName = 'PreToolUse'; additionalContext = $text } } | ConvertTo-Json -Compress -Depth 5
    }
    return $result
}

if ($MyInvocation.InvocationName -ne '.') {
    $r = Start-TurnBudget -RawJson ([Console]::In.ReadToEnd())
    if ($r.StdOut) { [Console]::Out.WriteLine($r.StdOut) }
    if ($r.StdErr) { [Console]::Error.WriteLine($r.StdErr) }
    exit 0
}
