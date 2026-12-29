# Plan 082 phase 0: read token usage from CLI output and from Claude session transcripts.
# Dot-source to use. Every function returns $null (not a guess) when the data is missing.
#
# Usage record, same field names as the gateway audit records so Get-AiUsageReport.ps1 reads it as is:
#   @{ inputTokens; cachedInputTokens; outputTokens; totalTokens; costUsd }
# inputTokens counts every input token (cached ones included, like the codex `input_tokens`), totalTokens = input + output.

function Get-TuNumber {
    param($Object, [string]$Name)
    if ($null -eq $Object) { return $null }
    $p = $Object.PSObject.Properties[$Name]
    if ($null -eq $p -or $null -eq $p.Value) { return $null }
    $v = 0L
    if ([long]::TryParse([string]$p.Value, [ref]$v)) { return $v }
    return $null
}

function New-UsageRecord {
    [CmdletBinding()]
    param([long]$InputTokens, [long]$CachedInputTokens, [long]$OutputTokens, $CostUsd = $null, $CacheWriteTokens = $null)
    $rec = [ordered]@{
        inputTokens       = $InputTokens
        cachedInputTokens = $CachedInputTokens
        outputTokens      = $OutputTokens
        totalTokens       = $InputTokens + $OutputTokens
        costUsd           = $(if ($null -ne $CostUsd) { [double]$CostUsd } else { $null })
    }
    if ($null -ne $CacheWriteTokens) { $rec['cacheWriteTokens'] = [long]$CacheWriteTokens }
    return $rec
}

# `claude -p --output-format json` prints one object (newer builds may print an array of events; the one with
# type = 'result' wins). Takes the parsed object. Returns a usage record or $null.
function Get-ClaudeJsonUsage {
    [CmdletBinding()]
    param($Json)
    if ($null -eq $Json) { return $null }
    $obj = $Json
    if ($Json -is [System.Collections.IEnumerable] -and $Json -isnot [string] -and $Json -isnot [pscustomobject]) {
        $obj = @($Json | Where-Object { $_ -and $_.PSObject.Properties['type'] -and $_.type -eq 'result' }) | Select-Object -Last 1
        if ($null -eq $obj) { return $null }
    }
    $u = $obj.PSObject.Properties['usage']
    if ($null -eq $u -or $null -eq $u.Value) { return $null }
    $u = $u.Value
    $in = Get-TuNumber $u 'input_tokens'
    $out = Get-TuNumber $u 'output_tokens'
    if ($null -eq $in -and $null -eq $out) { return $null }
    $read = [long](Get-TuNumber $u 'cache_read_input_tokens')
    $write = [long](Get-TuNumber $u 'cache_creation_input_tokens')
    $cost = $null
    $c = $obj.PSObject.Properties['total_cost_usd']
    if ($null -ne $c -and $null -ne $c.Value) { $cost = [double]$c.Value }
    return New-UsageRecord -InputTokens ([long]$in + $read + $write) -CachedInputTokens $read -OutputTokens ([long]$out) -CostUsd $cost -CacheWriteTokens $write
}

# Usage that lib/CodexEvents.ps1 collected from `turn.completed` events into State.Usage (sum over turns). $null when no turn reported usage.
function Get-CodexStateUsage {
    [CmdletBinding()]
    param($State)
    if ($null -eq $State -or $null -eq $State.Usage) { return $null }
    $u = $State.Usage
    return New-UsageRecord -InputTokens ([long]$u.Input) -CachedInputTokens ([long]$u.Cached) -OutputTokens ([long]$u.Output)
}

# Normalises a usage object that may have crossed a job boundary (PSCustomObject or hashtable) to a record, or $null.
function ConvertTo-UsageRecordOrNull {
    param($Usage)
    if ($null -eq $Usage) { return $null }
    $in = $null; $out = $null; $cached = 0; $cost = $null; $write = $null
    if ($Usage -is [System.Collections.IDictionary]) {
        $in = $Usage['inputTokens']; $out = $Usage['outputTokens']; $cached = $Usage['cachedInputTokens']; $cost = $Usage['costUsd']; $write = $Usage['cacheWriteTokens']
    }
    else {
        $in = Get-TuNumber $Usage 'inputTokens'; $out = Get-TuNumber $Usage 'outputTokens'; $cached = Get-TuNumber $Usage 'cachedInputTokens'; $cost = Get-TuNumber $Usage 'costUsd'; $write = Get-TuNumber $Usage 'cacheWriteTokens'
        $p = $Usage.PSObject.Properties['costUsd']; if ($p) { $cost = $p.Value }
    }
    if ($null -eq $in -or $null -eq $out) { return $null }
    return New-UsageRecord -InputTokens ([long]$in) -CachedInputTokens ([long]$cached) -OutputTokens ([long]$out) -CostUsd $cost -CacheWriteTokens $write
}

# --- Claude session transcripts (*.jsonl under %USERPROFILE%\.claude\projects\<project>\) ---------------------------------
# Format (read from a real transcript, Claude Code 2.1.x): one JSON object per line. An assistant message is written once per
# content block, all lines sharing message.id and message.usage {input_tokens, cache_creation_input_tokens,
# cache_read_input_tokens, output_tokens}; the output count grows while streaming, so per id the largest value of each field
# wins and each id counts as ONE model call. Tool results are user lines with message.content[].type = 'tool_result'
# (tool_use_id, content = string or [{type: text|image}]); the tool name comes from the matching assistant tool_use block.

function Get-ToolResultSize {
    param($Content)
    if ($null -eq $Content) { return 0 }
    if ($Content -is [string]) { return $Content.Length }
    $n = 0
    foreach ($part in @($Content)) {
        if ($part -is [string]) { $n += $part.Length; continue }
        $text = $part.PSObject.Properties['text']
        if ($text -and $text.Value) { $n += ([string]$text.Value).Length; continue }
        $src = $part.PSObject.Properties['source']
        if ($src -and $src.Value -and $src.Value.PSObject.Properties['data']) { $n += ([string]$src.Value.data).Length }
    }
    return $n
}

# One transcript file -> @{ calls; input; output; cacheRead; cacheWrite; models = @{ name = calls }; toolResults = @( @{ tool; chars } ) }
function Get-TranscriptUsage {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$Path)
    $byId = @{}
    $toolNames = @{}
    $results = New-Object System.Collections.Generic.List[object]
    foreach ($line in [IO.File]::ReadLines($Path)) {
        if ($line -notlike '*"usage"*' -and $line -notlike '*"tool_result"*') { continue }
        try { $e = $line | ConvertFrom-Json } catch { continue }
        $msg = $e.PSObject.Properties['message']
        if ($null -eq $msg -or $null -eq $msg.Value) { continue }
        $m = $msg.Value
        $role = [string]$m.role
        if ($role -eq 'assistant') {
            $id = [string]$m.id
            $u = $m.PSObject.Properties['usage']
            if ($id -and $u -and $u.Value) {
                if (-not $byId.ContainsKey($id)) { $byId[$id] = @{ in = 0L; out = 0L; read = 0L; write = 0L; model = [string]$m.model } }
                $r = $byId[$id]
                $r.in = [Math]::Max($r.in, [long](Get-TuNumber $u.Value 'input_tokens'))
                $r.out = [Math]::Max($r.out, [long](Get-TuNumber $u.Value 'output_tokens'))
                $r.read = [Math]::Max($r.read, [long](Get-TuNumber $u.Value 'cache_read_input_tokens'))
                $r.write = [Math]::Max($r.write, [long](Get-TuNumber $u.Value 'cache_creation_input_tokens'))
            }
            foreach ($b in @($m.content)) {
                if ($b -and $b.PSObject.Properties['type'] -and $b.type -eq 'tool_use' -and $b.id) { $toolNames[[string]$b.id] = [string]$b.name }
            }
        }
        elseif ($role -eq 'user' -and $m.content -isnot [string]) {
            foreach ($b in @($m.content)) {
                if ($b -and $b.PSObject.Properties['type'] -and $b.type -eq 'tool_result') {
                    $results.Add(@{ id = [string]$b.tool_use_id; chars = [long](Get-ToolResultSize $b.content) })
                }
            }
        }
    }
    $sum = @{ calls = $byId.Count; input = 0L; output = 0L; cacheRead = 0L; cacheWrite = 0L; models = @{}; toolResults = @() }
    foreach ($r in $byId.Values) {
        $sum.input += $r.in; $sum.output += $r.out; $sum.cacheRead += $r.read; $sum.cacheWrite += $r.write
        $name = if ($r.model) { $r.model } else { 'unknown' }
        $sum.models[$name] = 1 + [int]$sum.models[$name]
    }
    $sum.toolResults = @($results | ForEach-Object {
            $tool = if ($toolNames.ContainsKey($_.id)) { $toolNames[$_.id] } else { 'unknown' }
            @{ tool = $tool; chars = $_.chars }
        })
    return $sum
}

# --- claude -p --output-format stream-json --verbose (Invoke-AiWorker.ps1, claude family) --------------------------------------
# One JSON event per line: assistant (content blocks text / tool_use), user (tool results), result (final: result text, usage, total_cost_usd).

# Live-log text for one stream line: assistant text, a short "tool: Name target" line for tool_use, $null for everything else
# (and the raw line when it is not JSON, so nothing is lost).
function ConvertFrom-ClaudeStreamLine {
    [CmdletBinding()]
    param([string]$Line)
    if ([string]::IsNullOrWhiteSpace($Line)) { return $null }
    if (-not $Line.TrimStart().StartsWith('{')) { return $Line }
    try { $e = $Line | ConvertFrom-Json -ErrorAction Stop } catch { return $Line }
    if ($e.type -ne 'assistant' -or -not $e.PSObject.Properties['message'] -or $null -eq $e.message) { return $null }
    $parts = @()
    foreach ($b in @($e.message.content)) {
        if ($null -eq $b) { continue }
        if ($b.type -eq 'text' -and $b.text) { $parts += [string]$b.text }
        elseif ($b.type -eq 'tool_use') {
            $target = ''
            if ($b.input) {
                foreach ($k in 'file_path', 'path', 'command', 'pattern', 'description') {
                    $p = $b.input.PSObject.Properties[$k]
                    if ($p -and $p.Value) { $target = [string]$p.Value; break }
                }
            }
            if ($target.Length -gt 160) { $target = $target.Substring(0, 160) + '...' }
            $parts += "tool: $($b.name) $target".TrimEnd()
        }
    }
    if ($parts.Count -eq 0) { return $null }
    return ($parts -join "`n")
}

# What a claude `result` object says about the run: @{ StopReason; ServedModels }. ServedModels are the keys of modelUsage (every model
# that ran, subagents included), so a run that a safety filter moved to an older model can be told apart from the requested model.
function Get-ClaudeRunFacts {
    [CmdletBinding()]
    param($Json)
    $stop = if ($Json -and $Json.PSObject.Properties['stop_reason']) { [string]$Json.stop_reason } else { $null }
    $models = if ($Json -and $Json.PSObject.Properties['modelUsage'] -and $Json.modelUsage) { @($Json.modelUsage.PSObject.Properties | ForEach-Object { $_.Name }) } else { $null }
    return @{ StopReason = $stop; ServedModels = $models }
}

# Final answer of a stream: @{ Reply; Usage; Subtype; StopReason; ServedModels } from the last `result` event whose `result` is a string;
# Usage is $null when absent. Without such an event Reply is the text of the assistant events (or the raw output when there is none).
# A `result` event without a string (for example subtype error_max_turns) still gives the other fields.
function Get-ClaudeStreamResult {
    [CmdletBinding()]
    param([string]$Text)
    $last = $null; $lastAny = $null; $assistant = @()
    foreach ($line in ($Text -split "`r?`n")) {
        if (-not $line.TrimStart().StartsWith('{')) { continue }
        try { $e = $line | ConvertFrom-Json -ErrorAction Stop } catch { continue }
        if ($e.type -eq 'result') {
            $lastAny = $e
            if ($e.PSObject.Properties['result'] -and $e.result -is [string]) { $last = $e }
        }
        elseif ($e.type -eq 'assistant' -and $e.message) {
            foreach ($b in @($e.message.content)) { if ($b -and $b.type -eq 'text' -and $b.text) { $assistant += [string]$b.text } }
        }
    }
    $subtype = if ($lastAny -and $lastAny.PSObject.Properties['subtype']) { [string]$lastAny.subtype } else { $null }
    $facts = Get-ClaudeRunFacts -Json $lastAny
    if ($last) { return @{ Reply = [string]$last.result; Usage = (Get-ClaudeJsonUsage -Json $last); Subtype = $subtype } + $facts }
    return @{
        Reply = $(if ($assistant.Count) { $assistant -join "`n" } else { $Text })
        Usage = $(if ($lastAny) { Get-ClaudeJsonUsage -Json $lastAny } else { $null }); Subtype = $subtype
    } + $facts
}

# --- vibe --output-dir export.json (plan 082 phase 10) ---------------------------------------------------------------------
# Known fields (read from a real export of a failed run, vibe 3.2.1): outcome, stop_reason, usage, cost_usd, exit_code, limits.
# `usage` was null in that export, so the names inside it are not confirmed: the usual spellings are tried and anything
# unrecognised gives $null instead of a guess.
function Get-VibeExportUsage {
    [CmdletBinding()]
    param([string]$Path)
    if (-not $Path -or -not (Test-Path -LiteralPath $Path)) { return $null }
    try { $j = Get-Content -Raw -Encoding UTF8 -LiteralPath $Path | ConvertFrom-Json -ErrorAction Stop } catch { return $null }
    $u = $j.PSObject.Properties['usage']
    if ($null -eq $u -or $null -eq $u.Value) { return $null }
    $u = $u.Value
    $in = $null; $out = $null; $cached = $null
    foreach ($n in 'prompt_tokens', 'input_tokens', 'inputTokens') { if ($null -eq $in) { $in = Get-TuNumber $u $n } }
    foreach ($n in 'completion_tokens', 'output_tokens', 'outputTokens') { if ($null -eq $out) { $out = Get-TuNumber $u $n } }
    foreach ($n in 'cached_tokens', 'cached_input_tokens', 'cache_read_input_tokens', 'cachedInputTokens') { if ($null -eq $cached) { $cached = Get-TuNumber $u $n } }
    if ($null -eq $in -and $null -eq $out) {
        $total = Get-TuNumber $u 'total_tokens'
        if ($null -eq $total) { return $null }
        $in = $total; $out = 0
    }
    $cost = $null
    $c = $j.PSObject.Properties['cost_usd']
    if ($null -ne $c -and $null -ne $c.Value) { $cost = [double]$c.Value }
    return New-UsageRecord -InputTokens ([long]$in) -CachedInputTokens ([long]$cached) -OutputTokens ([long]$out) -CostUsd $cost
}
