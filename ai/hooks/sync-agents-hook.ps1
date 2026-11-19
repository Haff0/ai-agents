# PostToolUse hook: after an Edit/Write on ai/agents/*.md or ai/agents/registry.json, regenerate the agent files of every
# supported CLI (ai/tools/Sync-Agents.ps1). Never blocks the edit.
$ErrorActionPreference = 'Stop'
try {
    $payload = [Console]::In.ReadToEnd() | ConvertFrom-Json
    $path = $payload.tool_input.file_path
    if ($path -and ($path -replace '\\', '/') -match '/ai/agents/(?:[^/]+\.md|registry\.json)$') {
        & (Join-Path $PSScriptRoot '..' 'tools' 'Sync-Agents.ps1') *>$null
    }
} catch {
    [Console]::Error.WriteLine("sync-agents-hook: $($_.Exception.Message)")
}
exit 0
