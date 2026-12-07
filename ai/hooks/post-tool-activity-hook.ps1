# PostToolUse hook that closes the tool call started by tool-activity-hook.ps1 (activity phase 'end').
# - Reuses the runId and start time saved for the same callId and deletes the start-state file.
# - status is 'error' when the tool reported is_error or a non-zero exit_code, otherwise 'ok'.
# - Advisory: never blocks; always exits 0 (fail-open).
# - Dot-source to get Invoke-PostToolActivityLog; run directly as a hook to process stdin.
# - Keep compatible with Windows PowerShell 5.1.

. (Join-Path $PSScriptRoot 'tool-activity-hook.ps1')   # Read-CallStart, Add-ActivityRecord, New-ActivityBase, ...

function Get-ToolResponseExitCode {
    param($Response)
    $value = Get-OptionalProp $Response 'exit_code'
    $code = 0
    if ($null -ne $value -and [int]::TryParse([string]$value, [ref]$code)) { return $code }
    return $null
}

function Get-ToolCallStatus {
    param($Response)
    if ((Get-OptionalProp $Response 'is_error') -eq $true) { return 'error' }
    $exitCode = Get-ToolResponseExitCode $Response
    if ($null -ne $exitCode -and $exitCode -ne 0) { return 'error' }
    return 'ok'
}

function Get-ToolCallDurationMs {
    param($StartState)
    $elapsedTicks = [DateTime]::UtcNow.Ticks - [long]$StartState.startTicks
    return [int][Math]::Max(0, $elapsedTicks / 10000)
}

# The end record stays in the run the call started in; without a start state it resolves the run again.
function Get-PostRunId {
    param($StartState, $Entry, [string]$Cwd, [string]$SessionId = '')
    if ($StartState -and $StartState.runId) { return [string]$StartState.runId }
    return Resolve-ActivityRunId -HintPath $Entry.hintPath -Cwd $Cwd -SessionId $SessionId
}

function New-EndExtra {
    param($Payload, $StartState)
    $response = Get-OptionalProp $Payload 'tool_response'
    $extra = @{ phase = 'end'; status = (Get-ToolCallStatus $response); source = 'hook' }
    if ($StartState) { $extra['durationMs'] = Get-ToolCallDurationMs $StartState }
    $exitCode = Get-ToolResponseExitCode $response
    if ($null -ne $exitCode) { $extra['exitCode'] = $exitCode }
    return $extra
}

function Invoke-PostToolActivityLog {
    param([string]$RawJson)
    try {
        $payload = ConvertFrom-ActivityPayload $RawJson
        if (-not $payload) { return @{ ExitCode = 0; StdOut = ''; StdErr = '' } }
        $entry = ConvertTo-ActivityEntry -Payload $payload
        $callId = Get-ActivityCallId $payload
        $start = Read-CallStart -CallId $callId
        $cwd = [string](Get-PayloadString $payload 'cwd')
        $sessionId = [string](Get-PayloadString $payload 'session_id')
        $runId = Get-PostRunId -StartState $start -Entry $entry -Cwd $cwd -SessionId $sessionId
        $base = New-ActivityBase -Payload $payload -Entry $entry -RunId $runId -CallId $callId
        Add-ActivityRecord -Base $base -Extra (New-EndExtra -Payload $payload -StartState $start)
        return @{ ExitCode = 0; StdOut = ''; StdErr = '' }
    }
    catch {
        return @{ ExitCode = 0; StdOut = ''; StdErr = "[post-tool-activity] non-blocking log failure: $($_.Exception.Message)" }
    }
}

if ($MyInvocation.InvocationName -ne '.') {
    $res = Invoke-PostToolActivityLog -RawJson ([Console]::In.ReadToEnd())
    if ($res.StdErr) { [Console]::Error.WriteLine($res.StdErr) }
    exit 0
}
