<#
.SYNOPSIS
  Installs the build-guard PreToolUse hook for local AI CLIs (Antigravity, Codex, Cursor, Copilot, Gemini).
.DESCRIPTION
  Adds ai/hooks/build-guard-hook.ps1 to the per-machine CLI hook config files while preserving existing
  entries (such as git-guard-hook.ps1). Claude Code is registered in tracked .claude/settings.json.
.EXAMPLE
  pwsh -NoProfile -File ai/tools/Install-BuildGuard.ps1
  pwsh -NoProfile -File ai/tools/Install-BuildGuard.ps1 -Action Status
#>
param([ValidateSet('Install', 'Status')][string]$Action = 'Install')

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..')) -replace '\\', '/'
$hook = "$root/ai/hooks/build-guard-hook.ps1"
if (-not (Test-Path -LiteralPath $hook)) { throw "Missing hook script: $hook" }

function Get-Settings {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return [ordered]@{} }
    $data = Get-Content -Raw -Encoding UTF8 -LiteralPath $Path | ConvertFrom-Json -AsHashtable
    if ($null -eq $data) { return [ordered]@{} }
    return $data
}

function Save-Settings {
    param([string]$Path, $Data)
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Path) | Out-Null
    [IO.File]::WriteAllText($Path, (($Data | ConvertTo-Json -Depth 20) + "`n"), [Text.UTF8Encoding]::new($false))
    "configured: $($Path.Substring($root.Length + 1))"
}

function Get-HookCommand {
    param([string]$Client)
    return "pwsh -NoProfile -ExecutionPolicy Bypass -File `"$hook`" -Client $Client"
}

function Set-HookEntry {
    param($Existing, $Entry)
    $others = @($Existing | Where-Object { $_ -and ($_ | ConvertTo-Json -Depth 20 -Compress) -notmatch 'build-guard-hook\.ps1' })
    return , @($others + $Entry)
}

function Get-Section {
    param($Data, [string]$Name)
    if (-not $Data[$Name]) { $Data[$Name] = [ordered]@{} }
    return $Data[$Name]
}

if ($Action -eq 'Status') {
    foreach ($rel in @('.claude/settings.json', '.agents/hooks.json', '.codex/hooks.json', '.cursor/hooks.json', '.github/hooks/build-guard.json', '.gemini/settings.json')) {
        $p = "$root/$rel"
        # Claude Code runs the build guard through pre-tool-hook.ps1.
        $state = if (-not (Test-Path -LiteralPath $p)) { 'missing' } elseif ((Get-Content -Raw -LiteralPath $p) -match '(build-guard|pre-tool)-hook\.ps1') { 'installed' } else { 'not configured' }
        "$rel : $state"
    }
    return
}

# Antigravity: .agents/hooks.json
$path = "$root/.agents/hooks.json"
$data = Get-Settings $path
$data['build-guard'] = [ordered]@{ PreToolUse = @([ordered]@{ matcher = 'run_command'; hooks = @([ordered]@{ type = 'command'; command = (Get-HookCommand 'agy'); timeout = 30 }) }) }
Save-Settings $path $data

# Codex: .codex/hooks.json
$path = "$root/.codex/hooks.json"
if (Test-Path -LiteralPath $path) {
    $data = Get-Settings $path
    $hooks = Get-Section $data 'hooks'
    $hooks['PreToolUse'] = Set-HookEntry $hooks['PreToolUse'] ([ordered]@{ matcher = '^Bash$'; hooks = @([ordered]@{ type = 'command'; command = (Get-HookCommand 'codex'); timeout = 30 }) })
    Save-Settings $path $data
}

# Cursor: .cursor/hooks.json
$path = "$root/.cursor/hooks.json"
if (Test-Path -LiteralPath $path) {
    $data = Get-Settings $path
    $data['version'] = 1
    $hooks = Get-Section $data 'hooks'
    $hooks['beforeShellExecution'] = Set-HookEntry $hooks['beforeShellExecution'] ([ordered]@{ command = (Get-HookCommand 'cursor'); timeout = 30; failClosed = $true })
    Save-Settings $path $data
}

# GitHub Copilot CLI: .github/hooks/build-guard.json
if (Test-Path -LiteralPath "$root/.github/hooks") {
    $path = "$root/.github/hooks/build-guard.json"
    $data = [ordered]@{ version = 1; hooks = [ordered]@{ PreToolUse = @([ordered]@{ type = 'command'; matcher = 'Bash'; command = (Get-HookCommand 'copilot'); timeoutSec = 30 }) } }
    Save-Settings $path $data
}

# Gemini CLI: .gemini/settings.json
$path = "$root/.gemini/settings.json"
if (Test-Path -LiteralPath $path) {
    $data = Get-Settings $path
    $hooks = Get-Section $data 'hooks'
    $hooks['BeforeTool'] = Set-HookEntry $hooks['BeforeTool'] ([ordered]@{ matcher = 'run_shell_command'; hooks = @([ordered]@{ type = 'command'; name = 'build-guard'; command = (Get-HookCommand 'gemini'); timeout = 30000 }) })
    Save-Settings $path $data
}
