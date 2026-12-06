# Plan 082 phase 0 test: token usage readers (Claude transcript, claude JSON, codex turn.completed), Get-TokenReport.ps1,
# and the usage field of the ask-ai and worker audit records. No model, no network; writes only under the system temp directory.
# Run with: pwsh -NoProfile -File ai/tools/tests/Test-TokenReport.ps1
$ErrorActionPreference = 'Stop'
$tools = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
$fx = Join-Path $PSScriptRoot 'fixtures'
$pwsh = (Get-Process -Id $PID).Path
$work = Join-Path ([IO.Path]::GetTempPath()) ('token-report-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $work | Out-Null
$failures = 0
function Check([string]$Name, [bool]$Ok, $Detail = '') {
    if ($Ok) { Write-Host "PASS  $Name" }
    else { Write-Host "FAIL  $Name  $Detail"; $script:failures++ }
}

. (Join-Path $tools 'lib\TokenUsage.ps1')
. (Join-Path $tools 'lib\CodexEvents.ps1')
. (Join-Path $repoRoot 'ai\hooks\shell-audit-hook.ps1')   # Write-AuditRecord, used by the worker
$oldPath = $env:PATH; $oldAudit = $env:AI_SHELL_AUDIT_DIR; $oldCaller = $env:AI_CALLER; $oldDepth = $env:AI_CALL_DEPTH
$worktree = $null; $branch = $null

try {
    # 1. Transcript: 3 model calls (msg_1 is written on two lines and counts once, the larger output wins).
    $proj = Join-Path $work 'proj'
    New-Item -ItemType Directory -Force -Path (Join-Path $proj 'sess1\subagents') | Out-Null
    Copy-Item (Join-Path $fx 'token-session\session.jsonl') (Join-Path $proj 'sess1.jsonl')
    Copy-Item (Join-Path $fx 'token-session\subagents\*') (Join-Path $proj 'sess1\subagents')
    $u = Get-TranscriptUsage -Path (Join-Path $proj 'sess1.jsonl')
    Check 'transcript: calls counted once per message id' ($u.calls -eq 3) "calls=$($u.calls)"
    Check 'transcript: input, output, cache read, cache write totals' ($u.input -eq 9 -and $u.output -eq 200 -and $u.cacheRead -eq 2200 -and $u.cacheWrite -eq 1200) ($u | ConvertTo-Json -Compress -Depth 3)
    Check 'transcript: models counted' ($u.models['model-a'] -eq 2 -and $u.models['model-b'] -eq 1)
    $sorted = @($u.toolResults | Sort-Object { $_.chars } -Descending)
    Check 'transcript: tool results sized and named (string and array content)' ($sorted.Count -eq 2 -and $sorted[0].tool -eq 'Read' -and $sorted[0].chars -eq 54 -and $sorted[1].tool -eq 'Bash' -and $sorted[1].chars -eq 25) ($sorted | ConvertTo-Json -Compress)

    # 2. Get-TokenReport.ps1 end to end: main plus subagent totals.
    $rep = (& $pwsh -NoProfile -File (Join-Path $tools 'Get-TokenReport.ps1') -Session (Join-Path $proj 'sess1.jsonl') -Json | Out-String) | ConvertFrom-Json
    Check 'report: main totals' ($rep.main.calls -eq 3 -and $rep.main.output -eq 200 -and $rep.main.cacheRead -eq 2200) ($rep | ConvertTo-Json -Compress -Depth 4)
    Check 'report: subagent totals and type from meta file' (@($rep.subagents).Count -eq 1 -and $rep.subagents[0].type -eq 'helper' -and $rep.subagents[0].calls -eq 2 -and $rep.subagents[0].cacheRead -eq 70 -and $rep.subagents[0].cacheWrite -eq 50 -and $rep.subagentTotal.output -eq 10)
    Check 'report: top tool results ordered by size' ($rep.topToolResults[0].tool -eq 'Read' -and $rep.topToolResults[0].chars -eq 54)
    $text = (& $pwsh -NoProfile -File (Join-Path $tools 'Get-TokenReport.ps1') -Session (Join-Path $proj 'sess1.jsonl') | Out-String)
    Check 'report: compact table is short' (@($text -split "`r?`n" | Where-Object { $_ }).Count -le 8 -and $text -match 'cache_read' -and $text -match 'helper x1') $text

    # 3. claude --output-format json -> usage record.
    $cj = Get-Content -Raw -LiteralPath (Join-Path $fx 'claude-result.json') | ConvertFrom-Json
    $cu = Get-ClaudeJsonUsage -Json $cj
    Check 'claude json: usage record (input includes cache)' ($cu.inputTokens -eq 1003 -and $cu.cachedInputTokens -eq 900 -and $cu.outputTokens -eq 20 -and $cu.totalTokens -eq 1023 -and $cu.costUsd -eq 0.0123 -and $cu.cacheWriteTokens -eq 100) ($cu | ConvertTo-Json -Compress)
    Check 'claude json: array of events, result event wins' ((Get-ClaudeJsonUsage -Json @([pscustomobject]@{ type = 'system' }, $cj)).totalTokens -eq 1023)
    Check 'claude json: no usage gives null' ($null -eq (Get-ClaudeJsonUsage -Json ([pscustomobject]@{ result = 'x' })))

    # 4. codex turn.completed -> state usage.
    $state = New-CodexEventState
    Get-Content -LiteralPath (Join-Path $fx 'codex-exec-events.jsonl') | ForEach-Object { $null = ConvertFrom-CodexEventLine -Line $_ -State $state }
    $xu = Get-CodexStateUsage -State $state
    Check 'codex: usage from turn.completed' ($xu.inputTokens -eq 24763 -and $xu.cachedInputTokens -eq 24448 -and $xu.outputTokens -eq 122 -and $xu.totalTokens -eq 24885) ($xu | ConvertTo-Json -Compress)
    Check 'codex: no turn.completed gives null' ($null -eq (Get-CodexStateUsage -State (New-CodexEventState)))

    # 5. ask-ai.ps1 with a stub claude: the audit record keeps usage and cost; a plain-text CLI leaves usage null.
    $audit1 = Join-Path $work 'audit-ask'
    $stub = Join-Path $work 'stub.ps1'
    Set-Content -LiteralPath $stub -Encoding UTF8 -Value @'
$null = [Console]::In.ReadToEnd()
if ($env:STUB_JSON) { [Console]::Out.Write((Get-Content -Raw -LiteralPath $env:STUB_JSON)) } else { [Console]::Out.Write('plain answer') }
'@
    $regPath = Join-Path $work 'registry.json'
    $agent = [ordered]@{ command = $pwsh; installCheck = 'stub'; nonInteractive = @('-NoProfile', '-File', $stub); readOnlyFlags = @('--read-only'); promptViaStdin = $true
        outputFlags = @('--output-format', 'json'); forbiddenFlags = @('--write'); strengths = @('test'); costTier = 'unknown'; verified = $false }
    ([ordered]@{ version = 1; maxCallDepth = 1; agents = [ordered]@{ stub = $agent } } | ConvertTo-Json -Depth 8) | Set-Content -LiteralPath $regPath -Encoding UTF8
    $promptFile = Join-Path $work 'prompt.txt'
    Set-Content -LiteralPath $promptFile -Value 'Say hi.' -Encoding UTF8
    $env:AI_SHELL_AUDIT_DIR = $audit1; $env:AI_CALLER = 'test'; Remove-Item Env:AI_CALL_DEPTH -ErrorAction SilentlyContinue
    $env:STUB_JSON = Join-Path $fx 'claude-result.json'
    $out = (& $pwsh -NoProfile -File (Join-Path $tools 'ask-ai.ps1') -Target stub -PromptFile $promptFile -RegistryPath $regPath | Out-String) | ConvertFrom-Json
    $rec = @(Get-ChildItem -LiteralPath $audit1 -File | ForEach-Object { Get-Content -LiteralPath $_.FullName | ForEach-Object { $_ | ConvertFrom-Json } })
    Check 'ask-ai: answer still comes from result' ($out.ok -eq $true -and $out.summary -eq 'claude says hi') ($out | ConvertTo-Json -Compress)
    Check 'ask-ai: audit record carries usage and cost' ($rec.Count -eq 1 -and $rec[0].usage.totalTokens -eq 1023 -and $rec[0].usage.cachedInputTokens -eq 900 -and $rec[0].usage.costUsd -eq 0.0123) ($rec | ConvertTo-Json -Compress -Depth 4)
    $env:STUB_JSON = ''
    $audit2 = Join-Path $work 'audit-ask-plain'; $env:AI_SHELL_AUDIT_DIR = $audit2
    $null = & $pwsh -NoProfile -File (Join-Path $tools 'ask-ai.ps1') -Target stub -PromptFile $promptFile -RegistryPath $regPath
    $rec2 = @(Get-ChildItem -LiteralPath $audit2 -File | ForEach-Object { Get-Content -LiteralPath $_.FullName | ForEach-Object { $_ | ConvertFrom-Json } })
    Check 'ask-ai: no usage in the CLI output gives usage null' ($rec2.Count -eq 1 -and $null -eq $rec2[0].usage)

    # 5b. ask-ai with a codex-named stub: --json events give usage, --output-last-message gives the answer.
    $stub2 = Join-Path $work 'stub2.ps1'
    Set-Content -LiteralPath $stub2 -Encoding UTF8 -Value @'
$null = [Console]::In.ReadToEnd()
$i = [Array]::IndexOf($args, '--output-last-message')
if ($i -ge 0) { [IO.File]::WriteAllText($args[$i + 1], 'codex answer') }
[Console]::Out.Write((Get-Content -Raw -LiteralPath $env:STUB_EVENTS))
'@
    $regCodex = Join-Path $work 'registry-codex.json'
    $agent2 = [ordered]@{ command = $pwsh; installCheck = 'stub'; nonInteractive = @('-NoProfile', '-File', $stub2); readOnlyFlags = @('--read-only'); promptViaStdin = $true
        outputFlags = @('--output-last-message', '--json'); forbiddenFlags = @('--write'); strengths = @('test'); costTier = 'unknown'; verified = $false }
    ([ordered]@{ version = 1; maxCallDepth = 1; agents = [ordered]@{ codex = $agent2 } } | ConvertTo-Json -Depth 8) | Set-Content -LiteralPath $regCodex -Encoding UTF8
    $audit4 = Join-Path $work 'audit-ask-codex'; $env:AI_SHELL_AUDIT_DIR = $audit4
    $env:STUB_EVENTS = Join-Path $fx 'codex-exec-events.jsonl'
    $out4 = (& $pwsh -NoProfile -File (Join-Path $tools 'ask-ai.ps1') -Target codex -PromptFile $promptFile -RegistryPath $regCodex | Out-String) | ConvertFrom-Json
    $rec4 = @(Get-ChildItem -LiteralPath $audit4 -File | ForEach-Object { Get-Content -LiteralPath $_.FullName | ForEach-Object { $_ | ConvertFrom-Json } })
    Check 'ask-ai codex: answer from the last-message file, usage from --json events' ($out4.ok -eq $true -and $out4.summary -eq 'codex answer' -and $rec4.Count -eq 1 -and $rec4[0].usage.totalTokens -eq 24885 -and $rec4[0].usage.cachedInputTokens -eq 24448) ($out4 | ConvertTo-Json -Compress)
    Remove-Item Env:STUB_EVENTS -ErrorAction SilentlyContinue

    # 5c. claude stream-json: live-log text and the final result event.
    $stream = @(
        '{"type":"system","subtype":"init"}',
        '{"type":"assistant","message":{"content":[{"type":"text","text":"working"},{"type":"tool_use","name":"Read","input":{"file_path":"a.ps1"}}]}}',
        '{"type":"user","message":{"content":[{"type":"tool_result","content":"x"}]}}',
        ((Get-Content -Raw -LiteralPath (Join-Path $fx 'claude-result.json')).Trim())
    ) -join "`n"
    $sr = Get-ClaudeStreamResult -Text $stream
    Check 'stream: reply and usage from the final result event' ($sr.Reply -eq 'claude says hi' -and $sr.Usage.totalTokens -eq 1023)
    Check 'stream: live text for assistant and tool_use, nothing for other events' ((ConvertFrom-ClaudeStreamLine -Line (($stream -split "`n")[1])) -eq "working`ntool: Read a.ps1" -and $null -eq (ConvertFrom-ClaudeStreamLine -Line (($stream -split "`n")[0])))
    $nr = Get-ClaudeStreamResult -Text (($stream -split "`n")[0..2] -join "`n")
    Check 'stream: no result event gives assistant text and usage null' ($nr.Reply -eq 'working' -and $null -eq $nr.Usage)

    # 6. Worker with a fake codex that replays the events fixture: the audit record carries the summed usage.
    . (Join-Path $tools 'git\lib\GitGateway.ps1')
    $fakeDir = Join-Path $work 'fake-bin'; New-Item -ItemType Directory -Force -Path $fakeDir | Out-Null
    Set-Content -LiteralPath (Join-Path $fakeDir 'codex.cmd') -Value '@type "%FAKE_CODEX_EVENTS%"' -Encoding ASCII
    $wtParent = Join-Path $work 'wt-test'; New-Item -ItemType Directory -Force -Path $wtParent | Out-Null
    $worktree = Join-Path $wtParent 'usage'
    $branch = 'tmp-token-report-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
    Invoke-GatedGit -Root $repoRoot -GitArgs 'worktree', 'add', $worktree, '-b', $branch | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not create test worktree (git exit $LASTEXITCODE)" }
    $audit3 = Join-Path $work 'audit-worker'
    $env:PATH = "$fakeDir;$oldPath"; $env:AI_SHELL_AUDIT_DIR = $audit3; $env:AI_CALLER = 'test'
    $env:FAKE_CODEX_EVENTS = Join-Path $fx 'codex-exec-events.jsonl'
    $w = (& $pwsh -NoProfile -File (Join-Path $tools 'Invoke-AiWorker.ps1') -Target codex -Worktree $worktree -PromptFile $promptFile -TimeoutSec 120 | Out-String) | ConvertFrom-Json
    $wrec = @(Get-ChildItem -LiteralPath $audit3 -File | ForEach-Object { Get-Content -LiteralPath $_.FullName | ForEach-Object { $_ | ConvertFrom-Json } })
    Check 'worker: codex audit record carries usage from turn.completed' ($w.ok -eq $true -and $wrec.Count -eq 1 -and $wrec[0].via -eq 'worker' -and $wrec[0].usage.inputTokens -eq 24763 -and $wrec[0].usage.cachedInputTokens -eq 24448 -and $wrec[0].usage.outputTokens -eq 122 -and $wrec[0].usage.totalTokens -eq 24885) ($wrec | ConvertTo-Json -Compress -Depth 4)

    # 7. Get-AiUsageReport.ps1 counts the worker tokens.
    $rows = @(& $pwsh -NoProfile -File (Join-Path $tools 'Get-AiUsageReport.ps1') -AuditDir $audit3 -Json | Out-String | ConvertFrom-Json)
    Check 'usage report: worker row shows tokens' ($rows.Count -eq 1 -and $rows[0].via -eq 'worker' -and $rows[0].withUsage -eq 1 -and $rows[0].tokens -eq 24885) ($rows | ConvertTo-Json -Compress)
}
finally {
    if ($worktree -and (Test-Path -LiteralPath $worktree)) {
        Invoke-GatedGit -Root $repoRoot -GitArgs 'worktree', 'remove', '--force', $worktree | Out-Null
        Invoke-GatedGit -Root $repoRoot -GitArgs 'branch', '-d', $branch | Out-Null
    }
    Remove-Item Env:FAKE_CODEX_EVENTS, Env:STUB_JSON -ErrorAction SilentlyContinue
    $env:PATH = $oldPath
    foreach ($pair in @(@('AI_SHELL_AUDIT_DIR', $oldAudit), @('AI_CALLER', $oldCaller), @('AI_CALL_DEPTH', $oldDepth))) {
        if ($null -eq $pair[1]) { Remove-Item "Env:$($pair[0])" -ErrorAction SilentlyContinue } else { Set-Item "Env:$($pair[0])" $pair[1] }
    }
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failures -gt 0) { Write-Host "$failures check(s) FAILED"; exit 1 }
Write-Host 'All checks passed'
