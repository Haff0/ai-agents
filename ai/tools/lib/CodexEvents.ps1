# Parser for the JSONL events printed by `codex exec --json` (plan 081, phase 1).
# Dot-source it; loading only defines functions. One line in, one readable live-log text plus zero or more activity
# records out. The event shape is not verified against every Codex version, so every field is optional and
# nothing here throws: an unknown or malformed line returns $null.
#
#   $state = New-CodexEventState
#   $ev = ConvertFrom-CodexEventLine -Line $line -State $state
#   $ev.Text        one or more short lines for the live log (several lines are joined with a newline)
#   $ev.Activities  array of @{ Category; Tool; Target; Detail } (empty when the line is not an action)
#   $ev.Activity    the first activity or $null
#
# Items that start and complete (command, MCP call, web search) yield their activity on completion only. With a
# -State hashtable the start is remembered, so Get-CodexPendingActivities can still report an item whose completion
# never arrived. Text and targets are masked with Hide-Secret from ai/hooks/shell-audit-hook.ps1.

if (-not (Get-Command Hide-Secret -CommandType Function -ErrorAction SilentlyContinue)) {
    . (Join-Path $PSScriptRoot '..\..\hooks\shell-audit-hook.ps1')
}

function New-CodexEventState {
    return @{ Pending = @{}; Usage = $null }   # Usage: sum of the turn.completed usage fields (plan 082), read with Get-CodexStateUsage in lib/TokenUsage.ps1
}

function Get-CodexProp {
    param($Object, [string]$Name)
    if ($null -eq $Object) { return $null }
    $p = $Object.PSObject.Properties[$Name]
    if ($null -eq $p) { return $null }
    return $p.Value
}

# Masks, folds to one line and cuts to $Max characters.
function Format-CodexText {
    param($Value, [int]$Max = 200)
    if ($null -eq $Value) { return '' }
    $text = if ($Value -is [System.Collections.IEnumerable] -and $Value -isnot [string]) { (@($Value) | ForEach-Object { "$_" }) -join ' ' } else { [string]$Value }
    try { $text = Hide-Secret $text } catch { return '[text withheld]' }
    $text = ($text -replace '\s*[\r\n]+\s*', ' ').Trim()
    if ($text.Length -gt $Max) { $text = $text.Substring(0, $Max - 3) + '...' }
    return $text
}

function New-CodexResult {
    param([string[]]$Lines, $Activities = @())
    $acts = @($Activities | Where-Object { $null -ne $_ })
    return [pscustomobject]@{
        Text       = (@($Lines | Where-Object { $_ }) -join "`n")
        Activity   = $(if ($acts.Count -gt 0) { $acts[0] } else { $null })
        Activities = $acts
    }
}

function New-CodexActivity {
    param([string]$Category, [string]$Tool, $Target, [string]$Detail = '')
    return @{
        Category = $Category
        Tool     = $Tool
        Target   = (Format-CodexText $Target 200)
        Detail   = (Format-CodexText $Detail 160)
    }
}

# Turns one item.* event into a result. $Phase is started, updated or completed.
function Convert-CodexItem {
    param([string]$Phase, $Item, $State)
    $itemType = [string](Get-CodexProp $Item 'type')
    $id = [string](Get-CodexProp $Item 'id')
    if ($Phase -eq 'updated') { return $null }

    switch -CaseSensitive ($itemType) {
        'command_execution' {
            $cmd = Get-CodexProp $Item 'command'
            $pending = $null
            if ($State -and $id -and $State.Pending.ContainsKey($id)) { $pending = $State.Pending[$id] }
            if ($Phase -eq 'started') {
                if ($State -and $id) { $State.Pending[$id] = @{ Activity = (New-CodexActivity 'shell' 'command_execution' $cmd 'no exit code seen'); Seen = $true } }
                return New-CodexResult @("$ $(Format-CodexText $cmd 200)")
            }
            if ($null -eq $cmd -and $pending) { $target = $pending.Activity.Target } else { $target = $cmd }
            $exit = Get-CodexProp $Item 'exit_code'
            $status = [string](Get-CodexProp $Item 'status')
            $detail = if ($null -ne $exit) { "exit $exit" } elseif ($status) { $status } else { '' }
            if ($pending) { [void]$State.Pending.Remove($id) }
            $act = New-CodexActivity 'shell' 'command_execution' $target $detail
            $line = if ($pending) { "  -> $detail".TrimEnd() } else { "$ $($act.Target) ($detail)".Replace(' ()', '') }
            return New-CodexResult @($line) @($act)
        }
        'file_change' {
            if ($Phase -ne 'completed') { return $null }
            $changes = @(Get-CodexProp $Item 'changes')
            $status = [string](Get-CodexProp $Item 'status')
            $lines = @()
            $acts = @()
            foreach ($c in $changes) {
                if ($null -eq $c) { continue }
                $path = Get-CodexProp $c 'path'
                if (-not $path) { continue }
                $kind = [string](Get-CodexProp $c 'kind')
                if (-not $kind) { $kind = 'update' }
                $detail = if ($status -eq 'failed') { "$kind, failed" } else { $kind }
                $act = New-CodexActivity 'write' 'file_change' $path $detail
                $acts += $act
                $lines += "~ $($act.Target) ($kind)"
            }
            if ($acts.Count -eq 0) { return $null }
            return New-CodexResult $lines $acts
        }
        'mcp_tool_call' {
            $server = [string](Get-CodexProp $Item 'server')
            $tool = [string](Get-CodexProp $Item 'tool')
            $target = if ($server -and $tool) { "$server.$tool" } elseif ($tool) { $tool } else { $server }
            if ($Phase -eq 'started') {
                if ($State -and $id) { $State.Pending[$id] = @{ Activity = (New-CodexActivity 'invoke' 'mcp_tool_call' $target 'no result seen') } }
                return New-CodexResult @("# $(Format-CodexText $target 120)")
            }
            $status = [string](Get-CodexProp $Item 'status')
            $had = $State -and $id -and $State.Pending.ContainsKey($id)
            if ($had) { [void]$State.Pending.Remove($id) }
            $act = New-CodexActivity 'invoke' 'mcp_tool_call' $target $status
            $line = if ($had) { "  -> $status".TrimEnd() } else { "# $($act.Target) ($status)".Replace(' ()', '') }
            return New-CodexResult @($line) @($act)
        }
        'web_search' {
            $query = Get-CodexProp $Item 'query'
            if ($Phase -eq 'started') {
                if ($State -and $id) { $State.Pending[$id] = @{ Activity = (New-CodexActivity 'search' 'web_search' $query '') } }
                return New-CodexResult @("? $(Format-CodexText $query 200)")
            }
            $had = $State -and $id -and $State.Pending.ContainsKey($id)
            if ($had) { [void]$State.Pending.Remove($id) }
            $act = New-CodexActivity 'search' 'web_search' $query ''
            return New-CodexResult $(if ($had) { @() } else { @("? $($act.Target)") }) @($act)
        }
        'agent_message' {
            if ($Phase -ne 'completed') { return $null }
            $msg = Format-CodexText (Get-CodexProp $Item 'text') 200
            if (-not $msg) { return $null }
            return New-CodexResult @("> $msg")
        }
        'reasoning' {
            if ($Phase -ne 'completed') { return $null }
            $msg = Format-CodexText (Get-CodexProp $Item 'text') 200
            if (-not $msg) { return $null }
            return New-CodexResult @("(thinking) $msg")
        }
        'todo_list' {
            if ($Phase -ne 'completed') { return $null }
            $items = @(Get-CodexProp $Item 'items' | Where-Object { $null -ne $_ })
            $done = @($items | Where-Object { (Get-CodexProp $_ 'completed') -eq $true }).Count
            return New-CodexResult @("todo: $($items.Count) item(s), $done done")
        }
        'error' {
            return New-CodexResult @("ERROR: $(Format-CodexText (Get-CodexProp $Item 'message') 300)")
        }
        default { return $null }
    }
}

function ConvertFrom-CodexEventLine {
    [CmdletBinding()]
    param([string]$Line, [hashtable]$State)
    try {
        if ([string]::IsNullOrWhiteSpace($Line)) { return $null }
        $trimmed = $Line.Trim()
        if (-not $trimmed.StartsWith('{')) { return $null }
        $ev = $trimmed | ConvertFrom-Json -ErrorAction Stop
        if ($null -eq $ev) { return $null }

        $type = [string](Get-CodexProp $ev 'type')
        if (-not $type) {
            # Older shape: { id, msg: { type, ... } }.
            $msg = Get-CodexProp $ev 'msg'
            if ($null -eq $msg) { return $null }
            $legacyType = [string](Get-CodexProp $msg 'type')
            switch -CaseSensitive ($legacyType) {
                'agent_message' { return Convert-CodexItem 'completed' ([pscustomobject]@{ type = 'agent_message'; text = (Get-CodexProp $msg 'message') }) $State }
                'agent_reasoning' { return Convert-CodexItem 'completed' ([pscustomobject]@{ type = 'reasoning'; text = (Get-CodexProp $msg 'text') }) $State }
                'error' { return New-CodexResult @("ERROR: $(Format-CodexText (Get-CodexProp $msg 'message') 300)") }
                'exec_command_begin' { return Convert-CodexItem 'started' ([pscustomobject]@{ type = 'command_execution'; id = (Get-CodexProp $msg 'call_id'); command = (Get-CodexProp $msg 'command') }) $State }
                'exec_command_end' { return Convert-CodexItem 'completed' ([pscustomobject]@{ type = 'command_execution'; id = (Get-CodexProp $msg 'call_id'); command = $null; exit_code = (Get-CodexProp $msg 'exit_code') }) $State }
                default { return $null }
            }
        }

        switch -CaseSensitive ($type) {
            'thread.started' {
                $tid = Format-CodexText (Get-CodexProp $ev 'thread_id') 80
                return New-CodexResult @($(if ($tid) { "session started (thread $tid)" } else { 'session started' }))
            }
            'turn.completed' {
                $u = Get-CodexProp $ev 'usage'
                if ($null -eq $u) { return New-CodexResult @('turn done') }
                $in = Get-CodexProp $u 'input_tokens'
                $cached = Get-CodexProp $u 'cached_input_tokens'
                $out = Get-CodexProp $u 'output_tokens'
                if ($State -and ($null -ne $in -or $null -ne $out)) {
                    if ($null -eq $State.Usage) { $State.Usage = @{ Input = 0L; Cached = 0L; Output = 0L } }
                    $State.Usage.Input += [long]$in; $State.Usage.Cached += [long]$cached; $State.Usage.Output += [long]$out
                }
                $text = 'turn done:'
                if ($null -ne $in) { $text += " input $in" + $(if ($null -ne $cached) { " (cached $cached)" } else { '' }) + ',' }
                if ($null -ne $out) { $text += " output $out" }
                return New-CodexResult @($text.TrimEnd(',').Trim() + ' tokens')
            }
            'turn.failed' {
                $err = Get-CodexProp $ev 'error'
                $m = if ($null -ne $err -and $err -isnot [string]) { Get-CodexProp $err 'message' } else { $err }
                return New-CodexResult @("ERROR: $(Format-CodexText $m 300)")
            }
            'error' { return New-CodexResult @("ERROR: $(Format-CodexText (Get-CodexProp $ev 'message') 300)") }
            'item.started' { $item = Get-CodexProp $ev 'item'; if ($null -eq $item) { return $null }; return Convert-CodexItem 'started' $item $State }
            'item.updated' { return $null }
            'item.completed' { $item = Get-CodexProp $ev 'item'; if ($null -eq $item) { return $null }; return Convert-CodexItem 'completed' $item $State }
            default { return $null }
        }
    }
    catch { return $null }
}

# Activities of items that started but never completed (the stream ended or was cut). Clears them from the state.
function Get-CodexPendingActivities {
    param([hashtable]$State)
    if (-not $State -or -not $State.Pending) { return @() }
    $acts = @($State.Pending.Values | ForEach-Object { $_.Activity } | Where-Object { $null -ne $_ })
    $State.Pending.Clear()
    return $acts
}
