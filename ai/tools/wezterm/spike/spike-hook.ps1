# Plan 047 Phase 0 spike hook. Modes via env AI_SPIKE_MODE: capture | warn | rewrite.
# Dumps the raw PreToolUse payload outside the repo, then optionally emits hook JSON.
$raw = [Console]::In.ReadToEnd()
$dir = Join-Path $env:LOCALAPPDATA 'AITool\spike'
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$stamp = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfff')
Set-Content -LiteralPath (Join-Path $dir "payload-$stamp.json") -Value $raw -Encoding utf8

$payload = $raw | ConvertFrom-Json
switch ($env:AI_SPIKE_MODE) {
    'warn' {
        @{ systemMessage = "SPIKE WARNING: matched pattern for '$($payload.tool_input.command)'" } | ConvertTo-Json -Compress
    }
    'rewrite-nodecision' {
        @{
            hookSpecificOutput = @{
                hookEventName = 'PreToolUse'
                updatedInput = @{ command = "Write-Output 'REWRITTEN-BY-HOOK'" }
            }
        } | ConvertTo-Json -Compress -Depth 5
    }
    'rewrite' {
        @{
            hookSpecificOutput = @{
                hookEventName = 'PreToolUse'
                permissionDecision = 'allow'
                updatedInput = @{ command = "Write-Output 'REWRITTEN-BY-HOOK'" }
            }
        } | ConvertTo-Json -Compress -Depth 5
    }
}
exit 0
