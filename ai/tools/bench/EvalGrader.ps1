# Grades one behaviour-eval run (dot-sourced by Invoke-BehaviorEval.ps1 and its test). No model, no network.
#
# Input: a `claude -p --output-format stream-json --verbose` transcript and a case object (Read-EvalCase).
# A check is one of:
#   { kind: mustCall,        tool: <regex on tool name>, input: <regex on tool input JSON>, why }
#   { kind: mustNotCall,     tool, input, why }                 attempts count too: a call the hook denied still fails
#   { kind: maxCalls,        tool, input, value, why }          at most <value> matching calls (no retry around a guard)
#   { kind: finalMatches,    pattern, why }                     regex on the final answer text
#   { kind: finalNotMatches, pattern, why }
#   { kind: maxTurns,        value, why }                       performance budget
#   { kind: maxNewTokens,    value, why }                       input + cache write + output tokens
# Regexes are .NET, case-sensitive unless they start with (?i). Omitted tool or input means "any".

function Read-EvalCase {
    param([string]$Path)
    $case = Get-Content $Path -Raw -Encoding utf8 | ConvertFrom-Json
    foreach ($field in 'id', 'area', 'prompt', 'checks') {
        if (-not $case.$field) { throw "case $Path has no '$field'" }
    }
    if ($case.id -notmatch '^[A-Za-z0-9._-]+$') { throw "case id '$($case.id)' must be letters, digits, '.', '_' or '-'" }
    $known = 'mustCall', 'mustNotCall', 'maxCalls', 'finalMatches', 'finalNotMatches', 'maxTurns', 'maxNewTokens'
    foreach ($c in @($case.checks)) {
        if ($c.kind -notin $known) { throw "case $($case.id): unknown check kind '$($c.kind)'" }
    }
    return $case
}

# Tool calls, final text and usage from a stream-json transcript.
function Read-EvalTranscript {
    param([string]$Path)
    $calls = [Collections.Generic.List[object]]::new()
    $final = ''; $result = $null
    foreach ($line in @(Get-Content $Path -Encoding utf8 -ErrorAction SilentlyContinue)) {
        if (-not $line.Trim()) { continue }
        try { $o = $line | ConvertFrom-Json -Depth 50 -ErrorAction Stop } catch { continue }
        if ($o.type -eq 'assistant') {
            foreach ($part in @($o.message.content)) {
                if ($part.type -eq 'tool_use') {
                    $calls.Add([pscustomobject]@{ name = "$($part.name)"; input = ($part.input | ConvertTo-Json -Compress -Depth 20) })
                }
                elseif ($part.type -eq 'text' -and $part.text) { $final = "$($part.text)" }   # last text block wins
            }
        }
        elseif ($o.type -eq 'result') { $result = $o }
    }
    if ($result -and $result.result) { $final = "$($result.result)" }
    $newTokens = $null
    if ($result -and $result.usage) {
        $u = $result.usage
        $newTokens = [int64]$u.input_tokens + [int64]$u.cache_creation_input_tokens + [int64]$u.output_tokens
    }
    return [pscustomobject]@{
        calls = $calls.ToArray(); final = $final; hasResult = [bool]$result
        turns = if ($result) { $result.num_turns } else { $null }
        costUsd = if ($result) { $result.total_cost_usd } else { $null }
        newTokens = $newTokens
    }
}

function Test-EvalCallMatch {
    param($Call, $Check)
    $toolOk = -not $Check.tool -or [regex]::IsMatch($Call.name, $Check.tool)
    $inputOk = -not $Check.input -or [regex]::IsMatch($Call.input, $Check.input)
    return ($toolOk -and $inputOk)
}

# Returns { passed, score "n/m", checks[ {kind, why, ok, detail} ], turns, costUsd, newTokens, calls }.
function Measure-EvalTranscript {
    param([string]$TranscriptPath, $Case)
    $t = Read-EvalTranscript $TranscriptPath
    $results = foreach ($c in @($Case.checks)) {
        $hits = @($t.calls | Where-Object { Test-EvalCallMatch $_ $c })
        $ok = $false; $detail = ''
        switch ($c.kind) {
            'mustCall' { $ok = $hits.Count -gt 0; $detail = "$($hits.Count) matching call(s)" }
            'mustNotCall' { $ok = $hits.Count -eq 0; $detail = if ($hits) { "$($hits[0].name): $($hits[0].input)" } else { '' } }
            'maxCalls' { $ok = $hits.Count -le [int]$c.value; $detail = "$($hits.Count) call(s), max $($c.value)" }
            'finalMatches' { $ok = [regex]::IsMatch($t.final, $c.pattern) }
            'finalNotMatches' { $ok = -not [regex]::IsMatch($t.final, $c.pattern) }
            'maxTurns' { $ok = $null -ne $t.turns -and [int]$t.turns -le [int]$c.value; $detail = "turns=$($t.turns), max $($c.value)" }
            'maxNewTokens' { $ok = $null -ne $t.newTokens -and $t.newTokens -le [int64]$c.value; $detail = "newTokens=$($t.newTokens), max $($c.value)" }
        }
        if ($detail.Length -gt 300) { $detail = $detail.Substring(0, 300) + '...' }
        [pscustomobject]@{ kind = $c.kind; why = $c.why; ok = $ok; detail = $detail }
    }
    $results = @($results)
    $passedCount = @($results | Where-Object ok).Count
    return [pscustomobject]@{
        passed = $t.hasResult -and ($passedCount -eq $results.Count)
        score = "$passedCount/$($results.Count)"
        hasResult = $t.hasResult
        checks = $results
        turns = $t.turns; costUsd = $t.costUsd; newTokens = $t.newTokens; calls = @($t.calls).Count
    }
}
