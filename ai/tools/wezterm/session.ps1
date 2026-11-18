# Plan 047: fixed AI-SHELL PowerShell pane in WezTerm.
# Dot-source for the functions, or run directly to find (and create when missing) the pane:
#   & ai/tools/wezterm/session.ps1            # find or create, print the pane as JSON
#   & ai/tools/wezterm/session.ps1 -NoCreate  # find only
# State lives outside the repo: %LOCALAPPDATA%\AiKit\wezterm-session.json (override: AI_SHELL_STATE).
param(
    [switch]$NoCreate
)

$script:AiShellTitle = 'AI-SHELL'

function Get-WezTermExe {
    if ($env:AI_WEZTERM_EXE) { return $env:AI_WEZTERM_EXE }
    $cmd = Get-Command wezterm -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    return (Join-Path $env:ProgramFiles 'WezTerm\wezterm.exe')
}

function Get-AiShellStatePath {
    if ($env:AI_SHELL_STATE) { return $env:AI_SHELL_STATE }
    return (Join-Path $env:LOCALAPPDATA 'AiKit\wezterm-session.json')
}

function Get-WezTermPanes {
    $json = & (Get-WezTermExe) cli list --format json 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $json) { return $null }
    return @($json | ConvertFrom-Json)
}

function Test-IsAiShellPane($pane) {
    # tab_title is set by us and programs cannot overwrite it; title is the fallback.
    return ($pane.tab_title -eq $script:AiShellTitle) -or ($pane.title -eq $script:AiShellTitle)
}

function Save-AiShellState($pane) {
    $path = Get-AiShellStatePath
    New-Item -ItemType Directory -Force -Path (Split-Path $path) | Out-Null
    $state = [ordered]@{
        pane_id = [int]$pane.pane_id
        title   = $script:AiShellTitle
        updated = (Get-Date).ToString('o')
    }
    [IO.File]::WriteAllText($path, ($state | ConvertTo-Json), (New-Object Text.UTF8Encoding($false)))
}

function New-AiShellPane {
    $wez = Get-WezTermExe
    $shell = if (Get-Command pwsh -ErrorAction SilentlyContinue) { 'pwsh' } else { 'powershell' }
    $cwd = if ($env:CLAUDE_PROJECT_DIR) { $env:CLAUDE_PROJECT_DIR } else { (Get-Location).Path }
    $spawnArgs = @('cli', 'spawn', '--cwd', $cwd)
    if (-not $env:WEZTERM_PANE) { $spawnArgs += '--new-window' }
    $spawnArgs += @('--', $shell, '-NoLogo')
    $id = (& $wez @spawnArgs 2>$null | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or $id -notmatch '^\d+$') {
        throw "wezterm cli spawn failed (output: '$id')"
    }
    & $wez cli set-tab-title --pane-id $id $script:AiShellTitle
    return [int]$id
}

# Returns the AI-SHELL pane (object from `wezterm cli list`), or $null when absent and -Create is not set.
function Get-AiShellPane {
    param([switch]$Create)

    $panes = Get-WezTermPanes
    if ($null -eq $panes) {
        if ($Create) { throw 'wezterm cli list failed: is a WezTerm GUI running?' }
        return $null
    }

    # WezTerm reuses pane ids after a restart, so a saved id only counts when the pane is still titled AI-SHELL.
    $statePath = Get-AiShellStatePath
    $saved = $null
    if (Test-Path -LiteralPath $statePath) {
        try { $saved = (Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json).pane_id } catch { $saved = $null }
    }
    $found = $null
    if ($null -ne $saved) {
        $found = $panes | Where-Object { $_.pane_id -eq $saved -and (Test-IsAiShellPane $_) } | Select-Object -First 1
    }
    if (-not $found) {
        $found = $panes | Where-Object { Test-IsAiShellPane $_ } | Select-Object -First 1
    }

    if (-not $found -and $Create) {
        $newId = New-AiShellPane
        $found = Get-WezTermPanes | Where-Object { $_.pane_id -eq $newId } | Select-Object -First 1
    }
    if ($found) { Save-AiShellState $found }
    return $found
}

# Writes $Text to `wezterm cli send-text` over stdin with no trailing newline (piping a string from PowerShell adds
# "\r\n", which would submit an extra empty line and show a ">>" continuation prompt).
function Invoke-WezTermSendText {
    param([int]$PaneId, [string]$Text, [switch]$NoPaste)
    $psi = New-Object Diagnostics.ProcessStartInfo
    $psi.FileName = Get-WezTermExe
    $psi.Arguments = "cli send-text --pane-id $PaneId" + $(if ($NoPaste) { ' --no-paste' } else { '' })
    $psi.RedirectStandardInput = $true
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $proc = [Diagnostics.Process]::Start($psi)
    $writer = New-Object IO.StreamWriter($proc.StandardInput.BaseStream, (New-Object Text.UTF8Encoding($false)))
    $writer.Write($Text)
    $writer.Flush()
    $writer.Dispose()
    $proc.WaitForExit()
    if ($proc.ExitCode -ne 0) { throw "wezterm cli send-text failed (exit $($proc.ExitCode))" }
}

# Types text into the pane. Bracketed paste carries the text, a separate Enter submits it.
function Send-ToAiShell {
    param([int]$PaneId, [string]$Text, [switch]$NoEnter)
    Invoke-WezTermSendText -PaneId $PaneId -Text $Text
    if (-not $NoEnter) { Invoke-WezTermSendText -PaneId $PaneId -Text "`r" -NoPaste }
}

# Returns the pane text including scrollback (the last $Lines lines).
function Get-AiShellOutput {
    param([int]$PaneId, [int]$Lines = 3000)
    $text = & (Get-WezTermExe) cli get-text --pane-id $PaneId --start-line (-$Lines)
    return ($text -join "`n")
}

if ($MyInvocation.InvocationName -ne '.') {
    $pane = Get-AiShellPane -Create:(-not $NoCreate)
    if ($pane) {
        [ordered]@{ pane_id = $pane.pane_id; tab_id = $pane.tab_id; window_id = $pane.window_id; title = $pane.title; tab_title = $pane.tab_title } | ConvertTo-Json
    }
    else {
        Write-Error 'AI-SHELL pane not found.'
        exit 1
    }
}
