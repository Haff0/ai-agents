# Converts Claude stream-json lines into readable text and tool activity records.
if (-not (Get-Command Hide-Secret -CommandType Function -ErrorAction SilentlyContinue)) {
    . (Join-Path $PSScriptRoot '..\..\hooks\shell-audit-hook.ps1')
}
function ConvertFrom-ClaudeEventLine {
    param([string]$Line)
    try {
        if ([string]::IsNullOrWhiteSpace($Line)) { return $null }
        if (-not $Line.TrimStart().StartsWith('{')) { return [pscustomobject]@{ Text = $Line; Activities = @() } }
        $event = $Line | ConvertFrom-Json -ErrorAction Stop
        $activities = @()
        $textParts = @()
        if ($event.type -eq 'assistant' -and $event.message.content) {
            foreach ($item in $event.message.content) {
                if ($item.type -eq 'text' -and $item.text) { $textParts += [string]$item.text; continue }
                if ($item.type -ne 'tool_use') { continue }
                $category = switch -Regex ([string]$item.name) {
                    '^(Read)$' { 'read'; break }
                    '^(Grep|Glob)$' { 'search'; break }
                    '^(Edit|Write)$' { 'write'; break }
                    '^(Bash|PowerShell)$' { 'shell'; break }
                    '^(Agent|Task)$' { 'invoke'; break }
                    default { $null }
                }
                if ($category) {
                    $target = ''
                    foreach ($key in @('file_path', 'path', 'command', 'pattern', 'description')) {
                        if ($item.input -and $item.input.PSObject.Properties[$key] -and $item.input.$key) { $target = [string]$item.input.$key; break }
                    }
                    if (-not $target) { $target = $item.input | ConvertTo-Json -Compress -Depth 5 }
                    $activities += @{ Category = $category; Tool = [string]$item.name; Target = (Hide-Secret ([string]$target)); Detail = '' }
                    $textParts += "tool: $($item.name) $target".TrimEnd()
                }
            }
        }
        if ($event.type -eq 'user' -and $event.message.content) {
            foreach ($item in $event.message.content) { if ($item.type -eq 'tool_result') { $textParts += '[tool result]' } }
        }
        $text = (@($textParts | Where-Object { $_ }) -join "`n")
        return [pscustomobject]@{ Text = $text; Activities = @($activities) }
    }
    catch { return $null }
}
