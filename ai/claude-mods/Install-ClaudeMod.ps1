#requires -Version 7.3
<#
.SYNOPSIS
Registers a Claude mod from this folder in the user's Claude settings.

.DESCRIPTION
Adds the mod folder to env.CLAUDE_CODE_PLUGIN_DIRS in ~/.claude/settings.json, so every
session loads it. Other settings and other mod folders are kept. An older entry for a mod
folder with the same name is replaced. The previous file is saved as settings.json.bak.

.EXAMPLE
pwsh -NoProfile -File ai/claude-mods/Install-ClaudeMod.ps1

.EXAMPLE
pwsh -NoProfile -File ai/claude-mods/Install-ClaudeMod.ps1 -Uninstall
#>
[CmdletBinding()]
param(
    [string] $Name = 'navy-theme',
    [string] $SettingsPath = (Join-Path $HOME '.claude' 'settings.json'),
    [switch] $Uninstall
)

$ErrorActionPreference = 'Stop'

$modPath = Join-Path $PSScriptRoot $Name
if (-not (Test-Path (Join-Path $modPath '.claude-plugin' 'plugin.json'))) {
    throw "Mod not found: $modPath"
}

$settings = [ordered]@{}
if (Test-Path $SettingsPath) {
    $text = Get-Content $SettingsPath -Raw
    if ($text.Trim()) {
        $settings = $text | ConvertFrom-Json -AsHashtable
    }
    Copy-Item $SettingsPath "$SettingsPath.bak" -Force
}
else {
    New-Item -ItemType Directory -Force (Split-Path $SettingsPath) | Out-Null
}

if (-not $settings.Contains('env')) {
    $settings['env'] = [ordered]@{}
}

$separator = [IO.Path]::PathSeparator
$folders = @(
    "$($settings['env']['CLAUDE_CODE_PLUGIN_DIRS'])" -split $separator |
        Where-Object { $_ -and (Split-Path $_ -Leaf) -ne $Name }
)
if (-not $Uninstall) {
    $folders += $modPath
}

if ($folders.Count -gt 0) {
    $settings['env']['CLAUDE_CODE_PLUGIN_DIRS'] = $folders -join $separator
}
else {
    $settings['env'].Remove('CLAUDE_CODE_PLUGIN_DIRS')
}

$settings | ConvertTo-Json -Depth 100 | Set-Content $SettingsPath

$action = $Uninstall ? 'Removed' : 'Installed'
Write-Host "$action '$Name'. Quit the Claude app completely and open it again."
