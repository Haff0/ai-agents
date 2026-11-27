<#
.SYNOPSIS
  Installs the git gateway guard on this machine. Run by a person; the guard hook does not let an AI run it.
.DESCRIPTION
  1. Sets core.hooksPath of the workspace repo and every repo under reposDir to ai/hooks/git (second layer).
     It refuses a repo that already has another hooksPath or its own hooks.
  2. Adds the guard to the project config of the other AI CLIs (Codex, Cursor, Copilot, Antigravity, Gemini,
     opencode) with the absolute path of this checkout. Existing settings in those files are kept.
  Claude Code is registered in .claude/settings.json, which is tracked and not written here.
  -Action Status only reports. -Action Uninstall removes core.hooksPath again (the CLI configs are left).
.EXAMPLE
  pwsh -NoProfile -File ai/tools/git/Install-GitGuard.ps1 -Action Status
#>
param([ValidateSet('Install', 'Status', 'Uninstall')][string]$Action = 'Install')

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..')) -replace '\\', '/'
$project = Get-Content -Raw -Encoding UTF8 -LiteralPath "$root/ai/project.json" | ConvertFrom-Json
$hooksDir = "$root/ai/hooks/git"
$hook = "$root/ai/hooks/git-guard-hook.ps1"

$repos = @($root) + @($project.repos | ForEach-Object { "$root/$($project.paths.reposDir)/$_" })
foreach ($repo in $repos) {
    if (-not (Test-Path -LiteralPath "$repo/.git")) { "skip (no repo): $repo"; continue }
    $current = [string](git -C $repo config --get core.hooksPath)
    if ($Action -eq 'Status') { "$repo : core.hooksPath = $(if ($current) { $current } else { '(not set)' })"; continue }
    if ($current -and $current -ne $hooksDir) { Write-Warning "$repo already uses core.hooksPath '$current'; left unchanged."; continue }
    if ($Action -eq 'Uninstall') {
        if ($current) { git -C $repo config --local --unset core.hooksPath; "removed: $repo" }
        continue
    }
    $own = @(Get-ChildItem -LiteralPath (git -C $repo rev-parse --path-format=absolute --git-common-dir | Join-Path -ChildPath 'hooks') -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Extension -ne '.sample' })
    if ($own.Count -gt 0 -and -not $current) { Write-Warning "$repo has its own hooks ($($own.Name -join ', ')); left unchanged."; continue }
    git -C $repo config --local core.hooksPath $hooksDir
    "installed: $repo"
}
if ($Action -ne 'Install') { return }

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

# Replaces our entry (found by the hook file name) in a list and keeps the others.
function Set-HookEntry {
    param($Existing, $Entry)
    $others = @($Existing | Where-Object { $_ -and ($_ | ConvertTo-Json -Depth 20 -Compress) -notmatch 'git-guard-hook\.ps1' })
    return , @($others + $Entry)
}

function Get-Section {
    param($Data, [string]$Name)
    if (-not $Data[$Name]) { $Data[$Name] = [ordered]@{} }
    return $Data[$Name]
}

# Codex: .codex/hooks.json (trust it once with /hooks inside Codex).
$path = "$root/.codex/hooks.json"
$data = Get-Settings $path
$hooks = Get-Section $data 'hooks'
$hooks['PreToolUse'] = Set-HookEntry $hooks['PreToolUse'] ([ordered]@{ matcher = '^Bash$'; hooks = @([ordered]@{ type = 'command'; command = (Get-HookCommand 'codex'); timeout = 30 }) })
Save-Settings $path $data

# Cursor: .cursor/hooks.json
$path = "$root/.cursor/hooks.json"
$data = Get-Settings $path
$data['version'] = 1
$hooks = Get-Section $data 'hooks'
$hooks['beforeShellExecution'] = Set-HookEntry $hooks['beforeShellExecution'] ([ordered]@{ command = (Get-HookCommand 'cursor'); timeout = 30; failClosed = $true })
Save-Settings $path $data

# GitHub Copilot CLI: .github/hooks/git-guard.json
$path = "$root/.github/hooks/git-guard.json"
$data = [ordered]@{ version = 1; hooks = [ordered]@{ PreToolUse = @([ordered]@{ type = 'command'; matcher = 'Bash'; command = (Get-HookCommand 'copilot'); timeoutSec = 30 }) } }
Save-Settings $path $data

# Antigravity: .agents/hooks.json
$path = "$root/.agents/hooks.json"
$data = Get-Settings $path
$data['git-guard'] = [ordered]@{ PreToolUse = @([ordered]@{ matcher = 'run_command'; hooks = @([ordered]@{ type = 'command'; command = (Get-HookCommand 'agy'); timeout = 30 }) }) }
Save-Settings $path $data

# Gemini CLI: .gemini/settings.json
$path = "$root/.gemini/settings.json"
$data = Get-Settings $path
$hooks = Get-Section $data 'hooks'
$hooks['BeforeTool'] = Set-HookEntry $hooks['BeforeTool'] ([ordered]@{ matcher = 'run_shell_command'; hooks = @([ordered]@{ type = 'command'; name = 'git-guard'; command = (Get-HookCommand 'gemini'); timeout = 30000 }) })
Save-Settings $path $data

# opencode: deny rules (it has no command hook; the git hooks above are its second layer).
$path = "$root/opencode.json"
$data = Get-Settings $path
if (-not $data['$schema']) { $data['$schema'] = 'https://opencode.ai/config.json' }
$rules = @($data['permissions'] | Where-Object { $_ -and -not ($_.action -eq 'shell' -and $_.resource -match '^git') })
$rules += @('git *', 'git.exe *') | ForEach-Object { [ordered]@{ action = 'shell'; resource = $_; effect = 'deny' } }
$data['permissions'] = $rules
Save-Settings $path $data

''
'Next, by hand: open Codex in the workspace and trust the new hook with /hooks.'
