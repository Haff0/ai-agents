# Installs the personal WezTerm workspace setup on this machine (Windows). Safe to run again.
#
#   pwsh ai/tools/wezterm/personal/Install-WezTermSetup.ps1
#
# What it does:
#   1. Installs PowerShell 7 and WezTerm with winget when they are missing.
#   2. Copies wezterm.lua to ~\.wezterm.lua (an existing file is backed up first).
#   3. Copies the pane scripts to %LOCALAPPDATA%\AiKit\panes and open-wezterm.ps1 to %LOCALAPPDATA%\AiKit.
#   4. Sets the user environment variable AI_KIT_REPO to this checkout.
#   5. Builds agent-state.exe (needs the .NET SDK) and merges 3 hooks into ~\.claude\settings.json so the workspace
#      strip can show which Claude sessions wait for you. Existing settings are kept; a backup is written.
#   6. Creates the Start Menu shortcut "WezTerm AI" with the hotkey Ctrl+Alt+T (focus or start WezTerm).
#
# Not installed here: git, gh (gh auth login), Docker Desktop, the .NET SDK. Panes that need them say so.
# Optional user environment variables for the Cost tab: HRM_API_URL, HRM_API_KEY, HRM_PROJECT_ID.
[CmdletBinding()]
param(
    [string]$RepoPath = (Resolve-Path (Join-Path $PSScriptRoot '../../../..')).Path,
    [switch]$SkipPrograms,
    [switch]$SkipClaudeHooks,
    [switch]$SkipShortcut
)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$aitool = Join-Path $env:LOCALAPPDATA 'AiKit'
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'

function Step([string]$text) { Write-Host "==> $text" -ForegroundColor Cyan }

# 1. Programs
if (-not $SkipPrograms) {
    Step 'Programs'
    if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
        Write-Warning 'winget not found: install PowerShell 7 (Microsoft.PowerShell) and WezTerm (wez.wezterm) by hand.'
    }
    else {
        if (-not (Get-Command pwsh -ErrorAction SilentlyContinue)) { winget install --id Microsoft.PowerShell -e --accept-package-agreements --accept-source-agreements }
        if (-not (Get-Command wezterm-gui -ErrorAction SilentlyContinue) -and -not (Test-Path 'C:\Program Files\WezTerm\wezterm-gui.exe')) {
            winget install --id wez.wezterm -e --accept-package-agreements --accept-source-agreements
        }
    }
}

# 2. wezterm.lua
Step 'wezterm.lua'
$target = Join-Path $HOME '.wezterm.lua'
$source = Join-Path $here 'wezterm.lua'
if (Test-Path -LiteralPath $target) {
    if ((Get-FileHash $target).Hash -ne (Get-FileHash $source).Hash) {
        Copy-Item -LiteralPath $target -Destination "$target.bak-$stamp"
        Write-Host "    existing file backed up to $target.bak-$stamp"
    }
}
Copy-Item -LiteralPath $source -Destination $target -Force

# 3. Pane scripts
Step 'Pane scripts'
[void](New-Item -ItemType Directory -Force -Path (Join-Path $aitool 'panes'), (Join-Path $aitool 'bin'), (Join-Path $aitool 'src\agent-state'))
Copy-Item -Path (Join-Path $here 'panes\*.ps1') -Destination (Join-Path $aitool 'panes') -Force
Copy-Item -LiteralPath (Join-Path $here 'open-wezterm.ps1') -Destination $aitool -Force

# 4. Repo location
Step "AI_KIT_REPO = $RepoPath"
[Environment]::SetEnvironmentVariable('AI_KIT_REPO', $RepoPath, 'User')

# 5. agent-state.exe and Claude hooks
if (-not $SkipClaudeHooks) {
    Step 'agent-state.exe and Claude hooks'
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        Write-Warning 'The .NET SDK is missing: agent-state.exe was not built and the Claude hooks were not added.'
    }
    else {
        $src = Join-Path $aitool 'src\agent-state'
        Copy-Item -Path (Join-Path $here 'agent-state\*') -Destination $src -Force
        dotnet publish (Join-Path $src 'agent-state.csproj') -c Release -o (Join-Path $aitool 'bin') --nologo -v quiet
        if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

        $settingsPath = Join-Path $HOME '.claude\settings.json'
        [void](New-Item -ItemType Directory -Force -Path (Split-Path $settingsPath))
        $settings = if (Test-Path -LiteralPath $settingsPath) {
            Copy-Item -LiteralPath $settingsPath -Destination "$settingsPath.bak-$stamp"
            (Get-Content -Raw -LiteralPath $settingsPath) | ConvertFrom-Json -AsHashtable
        }
        else { @{} }
        if (-not $settings) { $settings = @{} }
        if (-not $settings.ContainsKey('hooks')) { $settings['hooks'] = @{} }
        foreach ($pair in @(@('UserPromptSubmit', 'prompt'), @('Notification', 'notify'), @('Stop', 'stop'))) {
            $event = $pair[0]; $arg = $pair[1]
            $cmd = 'exe="$LOCALAPPDATA/AiKit/bin/agent-state.exe"; if [ -x "$exe" ]; then exec "$exe" ' + $arg + '; fi; exit 0'
            $groups = @(if ($settings['hooks'].ContainsKey($event)) { $settings['hooks'][$event] })
            $present = $false
            foreach ($g in $groups) { foreach ($h in @($g['hooks'])) { if ($h['command'] -like '*agent-state.exe*') { $present = $true } } }
            if (-not $present) {
                $groups += @{ hooks = @(@{ type = 'command'; command = $cmd }) }
                $settings['hooks'][$event] = $groups
            }
        }
        $settings | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $settingsPath -Encoding utf8
        Write-Host '    hooks UserPromptSubmit / Notification / Stop in place (only new Claude sessions use them)'
    }
}

# 6. Start Menu shortcut with hotkey
if (-not $SkipShortcut) {
    Step 'Start Menu shortcut "WezTerm AI" (Ctrl+Alt+T)'
    $pwsh = (Get-Command pwsh -ErrorAction SilentlyContinue).Source
    if (-not $pwsh) { Write-Warning 'pwsh not found yet (open a new terminal after installing) - shortcut skipped.' }
    else {
        $lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'WezTerm AI.lnk'
        $sh = New-Object -ComObject WScript.Shell
        $l = $sh.CreateShortcut($lnk)
        $l.TargetPath = $pwsh
        $l.Arguments = '-NoLogo -NoProfile -WindowStyle Hidden -File "' + (Join-Path $aitool 'open-wezterm.ps1') + '"'
        $l.Hotkey = 'Ctrl+Alt+T'
        $l.WindowStyle = 7
        $l.Save()
    }
}

Step 'Done. Close WezTerm completely and open it again (or press Ctrl+Alt+T).'
