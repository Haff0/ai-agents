# Test the Codex JSONL event parser (ai/tools/lib/CodexEvents.ps1) and the --json wiring of Invoke-AiWorker.ps1.
# No AI CLI is started. Run with: pwsh -NoProfile -File ai/tools/tests/Test-CodexEvents.ps1
$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
. (Join-Path $repoRoot 'ai\hooks\shell-audit-hook.ps1')
. (Join-Path $repoRoot 'ai\tools\lib\CodexEvents.ps1')
. (Join-Path $repoRoot 'ai\tools\git\lib\GitGateway.ps1')
$fixture = Join-Path $PSScriptRoot 'fixtures\codex-exec-events.jsonl'
$failures = 0

function Check([string]$Name, [bool]$Ok, $Detail = '') {
    if ($Ok) { Write-Host "PASS  $Name" }
    else { Write-Host "FAIL  $Name  $Detail"; $script:failures++ }
}

# a) every fixture line maps as expected
$lines = @(Get-Content -LiteralPath $fixture -Encoding UTF8)
$state = New-CodexEventState
$results = [System.Collections.Generic.List[object]]::new()
foreach ($l in $lines) {
    $r = ConvertFrom-CodexEventLine -Line $l -State $state
    if ($null -ne $r) { $results.Add($r) }
}
$acts = @($results | Where-Object { $_ } | ForEach-Object { $_.Activities } | Where-Object { $_ })
$byCat = @{}
foreach ($a in $acts) { $byCat[$a.Category] = 1 + [int]$byCat[$a.Category] }
Check 'a1 fixture has 22 lines' ($lines.Count -eq 22) "got $($lines.Count)"
Check 'a2 shell activities: 2 completed commands' ($byCat['shell'] -eq 2) ($byCat | ConvertTo-Json -Compress)
Check 'a3 write activities: one per file change (3)' ($byCat['write'] -eq 3) ($byCat | ConvertTo-Json -Compress)
Check 'a4 invoke activity: 1 mcp call, target server.tool' ($byCat['invoke'] -eq 1 -and (@($acts | Where-Object { $_.Category -eq 'invoke' })[0].Target -eq 'docs.search'))
Check 'a5 search activity: 1 web search with the query as target' ($byCat['search'] -eq 1 -and (@($acts | Where-Object { $_.Category -eq 'search' })[0].Target -eq 'powershell jsonl streaming'))
Check 'a6 no activity for message, reasoning, todo, turn and error lines' ($acts.Count -eq 7) "total $($acts.Count)"

$write = @($acts | Where-Object { $_.Category -eq 'write' })
Check 'a7 file change detail is the kind' ((@($write | ForEach-Object { "$($_.Target):$($_.Detail)" }) -join ',') -eq 'src/App.cs:update,src/NewFile.cs:add,src/Old.cs:delete') (($write | ConvertTo-Json -Compress))
$cmd1 = $acts | Where-Object { $_.Category -eq 'shell' -and $_.Target -like 'pwsh*' } | Select-Object -First 1
Check 'a8 command activity: tool, target and exit detail' ($cmd1.Tool -eq 'command_execution' -and $cmd1.Target -eq 'pwsh -NoProfile -Command Get-ChildItem' -and $cmd1.Detail -eq 'exit 0') ($cmd1 | ConvertTo-Json -Compress)

$texts = @($results | Where-Object { $_ } | ForEach-Object { $_.Text -split "`n" })   # a file_change result has one line per file
Check 'a9 text lines are readable, not raw JSON' (@($texts | Where-Object { $_ -match '^\s*\{' }).Count -eq 0 -and $texts.Count -gt 10)
Check 'a10 text formats' (($texts -contains '$ pwsh -NoProfile -Command Get-ChildItem') -and ($texts -contains '~ src/App.cs (update)') -and ($texts -contains '> Updated the parser and added tests. Everything builds.') -and ($texts -contains '# docs.search') -and ($texts -contains '? powershell jsonl streaming')) ($texts -join ' | ')
Check 'a11 turn.completed text has token usage' (@($texts | Where-Object { $_ -match '^turn done: input 24763 \(cached 24448\), output 122 tokens$' }).Count -eq 1) ($texts -join ' | ')
Check 'a12 error and turn.failed give ERROR lines' (($texts -contains 'ERROR: stream disconnected, retrying') -and ($texts -contains 'ERROR: model overloaded')) ($texts -join ' | ')
$pending = @(Get-CodexPendingActivities -State $state)
Check 'a13 a started command with no completion is reported as pending' ($pending.Count -eq 1 -and $pending[0].Category -eq 'shell' -and $pending[0].Target -eq 'npm run long-task') ($pending | ConvertTo-Json -Compress)
Check 'a14 pending list is cleared after it is read' (@(Get-CodexPendingActivities -State $state).Count -eq 0)

$stateless = ConvertFrom-CodexEventLine -Line $lines[3]
$statelessDone = ConvertFrom-CodexEventLine -Line $lines[4]
Check 'a15 without a state a started command is text only and a completed one carries the activity' ($stateless.Activities.Count -eq 0 -and $statelessDone.Activities.Count -eq 1 -and $statelessDone.Text -eq '$ pwsh -NoProfile -Command Get-ChildItem (exit 0)') "$($statelessDone.Text)"

$legacyBegin = ConvertFrom-CodexEventLine -Line '{"id":"1","msg":{"type":"exec_command_begin","call_id":"c1","command":["pwsh","-c","ls"]}}' -State $state
$legacyEnd = ConvertFrom-CodexEventLine -Line '{"id":"2","msg":{"type":"exec_command_end","call_id":"c1","exit_code":0}}' -State $state
$legacyMsg = ConvertFrom-CodexEventLine -Line '{"id":"3","msg":{"type":"agent_message","message":"hello"}}'
Check 'a16 legacy msg shape: command begin/end and agent message' ($legacyBegin.Text -eq '$ pwsh -c ls' -and $legacyEnd.Activities.Count -eq 1 -and $legacyEnd.Activities[0].Target -eq 'pwsh -c ls' -and $legacyEnd.Activities[0].Detail -eq 'exit 0' -and $legacyMsg.Text -eq '> hello') "$($legacyBegin.Text) / $($legacyEnd.Text) / $($legacyMsg.Text)"

# b) malformed and unknown lines never throw and return $null
$bad = @(
    'this line is not json at all', '', '   ', '{', '{"type":', '[1,2,3]', '{}', '{"type":"mystery.event","value":42}',
    '{"type":"item.completed"}', '{"type":"item.completed","item":null}', '{"type":"item.completed","item":{"type":"future_item_kind"}}',
    '{"type":"turn.started"}', '{"type":"item.updated","item":{"id":"x","type":"todo_list"}}', '{"msg":{"type":"token_count"}}', '{"type":123}'
)
$threw = $false
$nonNull = @()
foreach ($b in $bad) {
    try { if ($null -ne (ConvertFrom-CodexEventLine -Line $b)) { $nonNull += $b } }
    catch { $threw = $true }
}
Check 'b1 malformed, unknown and uninteresting lines do not throw' (-not $threw)
Check 'b2 they all return $null' ($nonNull.Count -eq 0) ($nonNull -join ' | ')
Check 'b3 a $null line argument returns $null' ($null -eq (ConvertFrom-CodexEventLine -Line $null))

# c) secrets are masked in Text and Target
$secretLine = '{"type":"item.completed","item":{"id":"s1","type":"command_execution","command":"curl https://example.test --data api_key=abc123 -H \"Authorization: Bearer abcdefghijklmnop12345\"","exit_code":0,"status":"completed"}}'
$sec = ConvertFrom-CodexEventLine -Line $secretLine
Check 'c1 secret-looking command is masked in Text' ($sec.Text -notmatch 'abc123' -and $sec.Text -notmatch 'abcdefghijklmnop12345' -and $sec.Text -match 'REDACTED') $sec.Text
Check 'c2 secret-looking command is masked in Target' ($sec.Activity.Target -notmatch 'abc123' -and $sec.Activity.Target -notmatch 'abcdefghijklmnop12345' -and $sec.Activity.Target -match 'REDACTED') $sec.Activity.Target
$msgLine = '{"type":"item.completed","item":{"id":"m1","type":"agent_message","text":"set password=hunter2secret and go"}}'
Check 'c3 secret in an agent message is masked' ((ConvertFrom-CodexEventLine -Line $msgLine).Text -notmatch 'hunter2secret')
$longLine = '{"type":"item.completed","item":{"id":"l1","type":"agent_message","text":"' + ('x' * 500) + '"}}'
Check 'c4 message text is cut to about 200 characters' ((ConvertFrom-CodexEventLine -Line $longLine).Text.Length -le 205)

# d) Invoke-AiWorker.ps1 -DryRun lists --json and -o for codex
$worker = Join-Path $repoRoot 'ai\tools\Invoke-AiWorker.ps1'
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('codex-events-test-' + [guid]::NewGuid().ToString('N'))
$worktree = Join-Path (Join-Path $testRoot 'wt-test') 'worker'
$branch = 'tmp-codex-events-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
$promptFile = Join-Path $testRoot 'prompt.txt'
$created = $false
$oldDepth = $env:AI_CALL_DEPTH
try {
    New-Item -ItemType Directory -Force -Path $testRoot | Out-Null
    Set-Content -LiteralPath $promptFile -Value 'noop' -Encoding UTF8
    Invoke-GatedGit -Root $repoRoot -GitArgs 'worktree', 'add', $worktree, '-b', $branch | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not create test worktree (git exit $LASTEXITCODE)" }
    $created = $true
    Remove-Item Env:AI_CALL_DEPTH -ErrorAction SilentlyContinue
    $out = & pwsh -NoProfile -File $worker -Target codex -Worktree $worktree -PromptFile $promptFile -DryRun 2>&1 | Out-String
    $dry = $null
    try { $dry = $out | ConvertFrom-Json } catch { }
    $argList = if ($dry) { @($dry.args) } else { @() }
    Check 'd1 dry run succeeds for codex' ($dry -and $dry.dryRun -eq $true) $out
    Check 'd2 args contain --json' ($argList -contains '--json') ($argList -join ' ')
    Check 'd3 args contain -o followed by the last-message file' (($argList -contains '-o') -and ($argList[[array]::IndexOf($argList, '-o') + 1] -like '*.ai-worker-codex-last.md')) ($argList -join ' ')
}
finally {
    if ($created -and (Test-Path -LiteralPath $worktree)) {
        Invoke-GatedGit -Root $repoRoot -GitArgs 'worktree', 'remove', '--force', $worktree | Out-Null
        Invoke-GatedGit -Root $repoRoot -GitArgs 'branch', '-d', $branch | Out-Null
    }
    if ($null -eq $oldDepth) { Remove-Item Env:AI_CALL_DEPTH -ErrorAction SilentlyContinue } else { $env:AI_CALL_DEPTH = $oldDepth }
    Remove-Item -LiteralPath $testRoot -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failures -gt 0) { Write-Host "$failures check(s) FAILED"; exit 1 }
Write-Host 'All checks passed'
