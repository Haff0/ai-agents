# Checks .claude/settings.json: valid JSON, unused plugins are disabled, nothing a workflow needs is disabled.
# Run: pwsh -NoProfile -File ai/tools/tests/Test-ClaudeSettings.ps1

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
$path = Join-Path $root '.claude/settings.json'

$script:passed = 0
$script:failed = [Collections.Generic.List[string]]::new()
function Assert {
    param([string]$Name, [bool]$Condition, [string]$Detail = '')
    if ($Condition) { $script:passed++ } else { $script:failed.Add("$Name $Detail") }
}

# Plugins the workspace must never disable (name prefix before '@'). Atlassian MCP serves the Jira flow (skill jira-task).
$required = @('atlassian')
# Plugins this workspace does not use (plan 082, decision 2); they must be present and false.
$unused = @('neon-postgres', 'engineering')

$settings = $null
try { $settings = Get-Content -Raw -LiteralPath $path | ConvertFrom-Json } catch { }
Assert 'settings.json is valid JSON' ($null -ne $settings)

if ($settings) {
    $plugins = @{}
    if ($settings.PSObject.Properties['enabledPlugins']) {
        foreach ($p in $settings.enabledPlugins.PSObject.Properties) { $plugins[$p.Name] = $p.Value }
    }
    foreach ($name in $unused) {
        $keys = @($plugins.Keys | Where-Object { ($_ -split '@')[0] -eq $name })
        Assert "plugin '$name' is listed" ($keys.Count -gt 0)
        foreach ($k in $keys) { Assert "plugin '$k' is disabled" ($plugins[$k] -eq $false) }
    }
    foreach ($name in $required) {
        $off = @($plugins.Keys | Where-Object { ($_ -split '@')[0] -eq $name -and $plugins[$_] -eq $false })
        Assert "required plugin '$name' is not disabled" ($off.Count -eq 0) ($off -join ',')
    }
    # A global switch for claude.ai connectors would also turn off the Atlassian connector.
    $envOff = $false
    if ($settings.PSObject.Properties['env'] -and $settings.env.PSObject.Properties['ENABLE_CLAUDEAI_MCP_SERVERS']) {
        $envOff = ("$($settings.env.ENABLE_CLAUDEAI_MCP_SERVERS)" -match '^(0|false)$')
    }
    Assert 'claude.ai connectors are not switched off globally (Atlassian needs them)' (-not $envOff)
    Assert 'hooks are still registered' ($settings.PSObject.Properties['hooks'] -and $settings.hooks.PreToolUse.Count -gt 0)
    Assert 'permissions.deny is still present' ($settings.permissions.deny.Count -gt 0)
}

if ($script:failed.Count -gt 0) {
    Write-Host "FAILED: $($script:failed.Count) (passed $($script:passed))"
    $script:failed | ForEach-Object { Write-Host "  - $_" }
    exit 1
}
Write-Host "OK: $($script:passed) assertions passed"
