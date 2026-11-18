# PostToolUse hook: after an Edit/Write on ai/agents/*.md, copy agents to .claude/agents/. Never blocks the edit.
$ErrorActionPreference = 'Stop'
try {
    $payload = [Console]::In.ReadToEnd() | ConvertFrom-Json
    $path = $payload.tool_input.file_path
    if ($path -and ($path -replace '\\', '/') -like '*/ai/agents/*.md') {
        & (Join-Path $PSScriptRoot '..\tools\Sync-ClaudeAgents.ps1') *>$null
    }
} catch {
    [Console]::Error.WriteLine("sync-agents-hook: $($_.Exception.Message)")
}
exit 0
