# Plan 047 Phase 3: runs one command inside the fixed AI-SHELL WezTerm pane and returns its output and exit code.
# Called by ai/hooks/shell-audit-hook.ps1 (it rewrites Claude's PowerShell command into a call to this script);
# not meant to be typed by hand. Output is also logged (masked) as a `result` record linked by command_id.
#
# How it works: the pane runs the command in a child pwsh (so `exit`, exit codes and variables behave like a normal
# tool call) and tees its output to a temp file (exact text, no terminal wrapping). The pane screen is only polled for
# the end marker line, which carries the exit code.
param(
    [Parameter(Mandatory)][int]$PaneId,
    [Parameter(Mandatory)][string]$CommandId,
    [Parameter(Mandatory)][string]$EncodedCommand,
    [string]$Cwd = (Get-Location).Path,
    [int]$TimeoutSec = 120,
    [int]$MaxOutputChars = 20000,
    [string]$SessionId = '',
    [string]$ToolUseId = ''
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'session.ps1')
. (Join-Path $PSScriptRoot '..\..\hooks\shell-audit-hook.ps1')

function ConvertTo-PsLiteral([string]$Text) { return "'" + $Text.Replace("'", "''") + "'" }

function Get-CommandPreview([string]$Command) {
    $one = (Hide-Secret $Command) -replace '\s*[\r\n]+\s*', ' ; '
    if ($one.Length -gt 160) { $one = $one.Substring(0, 160) + '...' }
    return $one
}

# Looks for the end marker in the last screen lines; returns the exit code or $null while still running.
function Find-EndMarker([string]$Id) {
    $text = Get-AiShellOutput -PaneId $PaneId -Lines 60
    $m = [regex]::Match($text, "(?m)^<<AIS-END:${Id}:(?<code>-?\d+)>>\s*$")
    if ($m.Success) { return [int]$m.Groups['code'].Value }
    return $null
}

$started = Get-Date
$outFile = Join-Path ([IO.Path]::GetTempPath()) "ai-shell-$CommandId.out"
$mutex = New-Object Threading.Mutex($false, 'Global\AiKit-AiShell')
$locked = $false
$exitCode = 1
$output = ''
$status = 'ok'
try {
    $locked = $mutex.WaitOne([TimeSpan]::FromSeconds($TimeoutSec))
    if (-not $locked) { throw "Another command held the AI-SHELL pane for more than $TimeoutSec s." }

    $pane = Get-AiShellPane
    if (-not $pane -or $pane.pane_id -ne $PaneId) {
        $status = 'pane-missing'
        throw "AI-SHELL pane $PaneId is gone. Reopen it with: & '$PSScriptRoot\session.ps1'"
    }

    $command = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($EncodedCommand))
    # pwsh -Command reports 1 for a failing native command; hand the native exit code back like a plain tool call would.
    $childScript = $command + "`n" + '$__q = $?; if (-not $__q -and $LASTEXITCODE) { exit $LASTEXITCODE }'
    $childB64 = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($childScript))
    $preview = ConvertTo-PsLiteral ("[AI $CommandId] " + (Get-CommandPreview $command))
    # The end marker is built by concatenation so the echoed input line never matches the marker regex.
    $line = @(
        "Set-Location -LiteralPath $(ConvertTo-PsLiteral $Cwd)"
        "Write-Host $preview -ForegroundColor Cyan"
        '[Console]::OutputEncoding = [Text.Encoding]::UTF8; $global:LASTEXITCODE = 0'
        "& pwsh -NoProfile -NonInteractive -EncodedCommand '$childB64' 2>&1 | Tee-Object -FilePath $(ConvertTo-PsLiteral $outFile)"
        "Write-Host ('<<AIS-' + 'END:${CommandId}:' + `$LASTEXITCODE + '>>')"
    ) -join '; '

    Send-ToAiShell -PaneId $PaneId -Text $line

    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    $code = $null
    # Each poll spawns `wezterm cli get-text`, so poll fast at first (short commands) and back off for long ones.
    $delayMs = 150
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds $delayMs
        $delayMs = [Math]::Min(1000, [int]($delayMs * 1.5))
        $code = Find-EndMarker $CommandId
        if ($null -ne $code) { break }
    }
    if ($null -ne $code) { $exitCode = $code }
    else {
        # Interrupt whatever is still running so the next command starts clean.
        Invoke-WezTermSendText -PaneId $PaneId -Text ([string][char]3) -NoPaste
        $status = 'timeout'
        $exitCode = 124
    }
    if (Test-Path -LiteralPath $outFile) { $output = (Get-Content -LiteralPath $outFile -Raw -Encoding UTF8) }
    if ($null -eq $output) { $output = '' }
    $output = $output.TrimEnd()
    if ($status -eq 'timeout') { $output += "`n[AI-SHELL] timed out after $TimeoutSec s; sent Ctrl+C to the pane." }
}
catch {
    if ($status -eq 'ok') { $status = 'error' }
    $output = "[AI-SHELL] $($_.Exception.Message)"
    $exitCode = 125
}
finally {
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
    Remove-Item -LiteralPath $outFile -Force -ErrorAction SilentlyContinue
}

$stored = Hide-Secret $output
if ($stored.Length -gt $MaxOutputChars) { $stored = $stored.Substring(0, $MaxOutputChars) + '...[truncated]' }
try {
    Write-AuditRecord ([ordered]@{
            type        = 'result'
            ts          = (Get-Date).ToString('o')
            ai          = 'claude'
            session_id  = $SessionId
            tool_use_id = $ToolUseId
            command_id  = $CommandId
            status      = $status
            exit_code   = $exitCode
            duration_ms = [int]((Get-Date) - $started).TotalMilliseconds
            output      = $stored
        })
}
catch { [Console]::Error.WriteLine("audit result not written: $($_.Exception.Message)") }

if ($output) { Write-Output $output }
exit $exitCode
