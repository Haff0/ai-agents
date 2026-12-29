# Test the worker audit record without starting a real AI CLI.
# Run with: pwsh -NoProfile -File ai/tools/tests/Test-AiWorkerAudit.ps1
$ErrorActionPreference = 'Stop'
$worker = Join-Path $PSScriptRoot '..\Invoke-AiWorker.ps1'
. (Join-Path $PSScriptRoot '..\lib\TokenUsage.ps1')   # Get-ClaudeStreamResult
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('worker-audit-test-' + [guid]::NewGuid().ToString('N'))
$fakeDir = Join-Path $testRoot 'fake-bin'
$promptFile = Join-Path $testRoot 'prompt.txt'
$auditRoot = Join-Path $testRoot 'audits'
$worktreeParent = Join-Path $testRoot 'wt-test'
$worktree = Join-Path $worktreeParent 'worker'
$plainWorktree = Join-Path $worktreeParent 'plain'
$branch = 'tmp-worker-audit-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
$worktreeCreated = $false
$oldPath = $env:PATH
$oldAuditDir = $env:AI_SHELL_AUDIT_DIR
$oldCaller = $env:AI_CALLER
$oldDepth = $env:AI_CALL_DEPTH
$failures = 0

function Check([string]$Name, [bool]$Ok, $Detail = '') {
    if ($Ok) { Write-Host "PASS  $Name" }
    else { Write-Host "FAIL  $Name  $Detail"; $script:failures++ }
}

function Invoke-Worker([string]$WorktreePath, [string]$AuditDir, [string]$ExitCode, [switch]$DryRun) {
    $env:PATH = "$fakeDir;$oldPath"
    $env:AI_SHELL_AUDIT_DIR = $AuditDir
    $env:AI_CALLER = 'test-ai'
    Remove-Item Env:AI_CALL_DEPTH -ErrorAction SilentlyContinue
    $args = @('-NoProfile', '-File', $worker, '-Target', 'codex', '-Worktree', $WorktreePath, '-PromptFile', $promptFile, '-TimeoutSec', '60')
    if ($DryRun) { $args += '-DryRun' }
    $env:FAKE_CODEX_EXIT = $ExitCode
    $output = & pwsh @args 2>&1 | Out-String
    $exit = $LASTEXITCODE
    try { $json = $output | ConvertFrom-Json } catch { $json = $null }
    return @{ Json = $json; Exit = $exit; Output = $output }
}

function Get-AuditRecords([string]$AuditDir) {
    if (-not (Test-Path -LiteralPath $AuditDir)) { return @() }
    $files = @(Get-ChildItem -LiteralPath $AuditDir -File)
    return @($files | ForEach-Object { Get-Content -LiteralPath $_.FullName | ForEach-Object { $_ | ConvertFrom-Json } })
}

New-Item -ItemType Directory -Force -Path $fakeDir, $worktreeParent, $plainWorktree, $auditRoot | Out-Null
Set-Content -LiteralPath (Join-Path $fakeDir 'codex.cmd') -Value '@exit /b %FAKE_CODEX_EXIT%' -Encoding ASCII
$prompt = "Check marker SECRET-MARK-12345. Keep this prompt private."
Set-Content -LiteralPath $promptFile -Value $prompt -NoNewline -Encoding UTF8
. (Join-Path $PSScriptRoot '..\git\lib\GitGateway.ps1')

try {
    Invoke-GatedGit -Root $repoRoot -GitArgs 'worktree', 'add', $worktree, '-b', $branch | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not create test worktree (git exit $LASTEXITCODE)" }
    $worktreeCreated = $true

    $successDir = Join-Path $auditRoot 'success'
    $success = Invoke-Worker $worktree $successDir '0'
    $successRecords = @(Get-AuditRecords $successDir)
    $successRecord = if ($successRecords.Count -eq 1) { $successRecords[0] } else { $null }
    Check 'exit 0 reports success and writes one worker audit record' ($success.Json.ok -eq $true -and $successRecords.Count -eq 1 -and $successRecord.type -eq 'cross-ai-call' -and $successRecord.via -eq 'worker' -and $successRecord.target -eq 'codex' -and $successRecord.launched -eq $true -and $successRecord.ok -eq $true -and $null -eq $successRecord.error -and $successRecord.ai -eq 'test-ai' -and $successRecord.promptChars -eq $prompt.Length -and $successRecord.promptSha256 -match '^[0-9a-f]{64}$') $success.Output

    $failureDir = Join-Path $auditRoot 'failure'
    $failure = Invoke-Worker $worktree $failureDir '3'
    $failureRecords = @(Get-AuditRecords $failureDir)
    $failureRecord = if ($failureRecords.Count -eq 1) { $failureRecords[0] } else { $null }
    Check 'exit 3 reports failure and records the CLI exit' ($failure.Json.ok -eq $false -and $failureRecords.Count -eq 1 -and $failureRecord.ok -eq $false -and $failureRecord.error -eq 'cli-exit-nonzero' -and $failureRecord.exitCode -eq 3) $failure.Output

    # Plan 082: lean flags and the default effort by tier come from the registry; claude streams JSON events for the live log.
    $codexDry = (Invoke-Worker $worktree (Join-Path $auditRoot 'dry-codex') '0' -DryRun).Json
    Check 'dry run codex: default effort by tier, no read-only lean flags' ($codexDry.effort -eq 'medium' -and ($codexDry.args -join ' ') -notmatch 'ephemeral|project_doc_max_bytes' -and $codexDry.args -contains '--json') ($codexDry | ConvertTo-Json -Compress)
    $claudeDry = (& pwsh -NoProfile -File $worker -Target claude -Worktree $worktree -PromptFile $promptFile -Tier T2 -DryRun | Out-String) | ConvertFrom-Json
    $ca = $claudeDry.args -join ' '
    Check 'dry run claude: stream-json, lean flags (no --no-session-persistence), effort by tier' ($ca -match '-p --output-format stream-json --verbose' -and $ca -match '--strict-mcp-config' -and $ca -notmatch '--disable-slash-commands' -and $ca -match '--exclude-dynamic-system-prompt-sections' -and $ca -match '--append-system-prompt' -and $ca -notmatch 'no-session-persistence' -and $claudeDry.effort -eq 'medium') $ca
    Check 'dry run claude: turn cap by tier, no budget flag' ($ca -match '--max-turns 60( |$)' -and $ca -notmatch 'max-budget-usd') $ca
    $claudeT4 = ((& pwsh -NoProfile -File $worker -Target claude -Worktree $worktree -PromptFile $promptFile -Tier T4 -DryRun | Out-String) | ConvertFrom-Json).args -join ' '
    $claudeNoTier = ((& pwsh -NoProfile -File $worker -Target claude -Worktree $worktree -PromptFile $promptFile -DryRun | Out-String) | ConvertFrom-Json).args -join ' '
    Check 'dry run claude: T4 cap 150, no tier uses the T2 cap' ($claudeT4 -match '--max-turns 150( |$)' -and $claudeNoTier -match '--max-turns 60( |$)') "$claudeT4 | $claudeNoTier"
    $maxTurnsStream = @(
        '{"type":"assistant","message":{"content":[{"type":"text","text":"half done"}]}}'
        '{"type":"result","subtype":"error_max_turns","is_error":true,"num_turns":61,"total_cost_usd":0.5,"usage":{"input_tokens":10,"cache_read_input_tokens":0,"cache_creation_input_tokens":5,"output_tokens":7}}'
    ) -join "`n"
    $msr = Get-ClaudeStreamResult -Text $maxTurnsStream
    Check 'stream result at the turn limit: subtype, assistant text, usage with cost' ($msr.Subtype -eq 'error_max_turns' -and $msr.Reply -eq 'half done' -and $msr.Usage.outputTokens -eq 7 -and $msr.Usage.costUsd -eq 0.5) ($msr | ConvertTo-Json -Compress -Depth 4)

    # Claude worker end to end with a fake claude: a refusal is a failure, and the audit names the models that ran.
    Set-Content -LiteralPath (Join-Path $fakeDir 'claude.cmd') -Encoding ASCII -Value ('@pwsh -NoProfile -File "' + (Join-Path $testRoot 'fake-claude.ps1') + '" %*')
    Set-Content -LiteralPath (Join-Path $testRoot 'fake-claude.ps1') -Encoding UTF8 -Value @'
$null = [Console]::In.ReadToEnd()
[Console]::Out.WriteLine('{"type":"result","subtype":"success","is_error":false,"result":"partial","stop_reason":"' + $env:FAKE_CLAUDE_STOP + '","modelUsage":{"model-new":{},"model-old":{}},"usage":{"input_tokens":1,"output_tokens":1}}')
'@
    $env:PATH = "$fakeDir;$oldPath"; $env:AI_CALLER = 'test-ai'
    Remove-Item Env:AI_CALL_DEPTH -ErrorAction SilentlyContinue
    if ((Get-Command claude).Source -ne (Join-Path $fakeDir 'claude.cmd')) { throw 'claude does not resolve to the fake CLI; stopping before a paid call' }
    foreach ($stop in 'end_turn', 'refusal') {
        $env:FAKE_CLAUDE_STOP = $stop
        $env:AI_SHELL_AUDIT_DIR = Join-Path $auditRoot "claude-$stop"
        $run = (& pwsh -NoProfile -File $worker -Target claude -Worktree $worktree -PromptFile $promptFile -TimeoutSec 120 | Out-String) | ConvertFrom-Json
        $recs = @(Get-AuditRecords $env:AI_SHELL_AUDIT_DIR)
        $wantOk = $stop -eq 'end_turn'
        $wantError = if ($wantOk) { $null } else { 'model-declined' }
        Check "claude worker: stop_reason $stop gives ok=$wantOk and the audit lists the served models" ($run.ok -eq $wantOk -and $recs.Count -eq 1 -and $recs[0].error -eq $wantError -and ($recs[0].servedModels -join ',') -eq 'model-new,model-old') ($run | ConvertTo-Json -Compress)
        if ($run.lastMessageFile) { Remove-Item -LiteralPath $run.lastMessageFile -ErrorAction SilentlyContinue }   # it would block the worktree cleanup
    }
    Remove-Item Env:FAKE_CLAUDE_STOP -ErrorAction SilentlyContinue

    # Plan 082 phase 10: vibe worker. Fake vibe.cmd -> fake-vibe.ps1 writes export.json into --output-dir and prints a JSON answer.
    $vibeDry = (& pwsh -NoProfile -File $worker -Target vibe -Worktree $worktree -PromptFile $promptFile -DryRun | Out-String) | ConvertFrom-Json
    $va = $vibeDry.args -join ' '
    Check 'dry run vibe: auto-approve policy, free-only, token cap by tier, no --yolo/--auto-approve flag' ($va -match '--approval-policy auto-approve' -and $va -notmatch 'accept-edits' -and $va -match '--max-price 0' -and $va -match '--max-tokens 300000' -and $va -match '--output json' -and $va -match '--prompt-file' -and $va -match '--output-dir' -and $va -notmatch '--yolo' -and $va -notmatch '--auto-approve ') $va
    $vibeT3 = (& pwsh -NoProfile -File $worker -Target vibe -Worktree $worktree -PromptFile $promptFile -Tier T3 -DryRun | Out-String) | ConvertFrom-Json
    Check 'dry run vibe: tier T3 raises the token cap' (($vibeT3.args -join ' ') -match '--max-tokens 500000')
    # The free vibe model accepts only low/high/max thinking: the default (tier T2) and a requested medium must both reach vibe as low.
    $vibeEff = @{}
    foreach ($e in '', 'medium', 'xhigh', 'high') {
        $dryArgs = @('-Target', 'vibe', '-Worktree', $worktree, '-PromptFile', $promptFile, '-DryRun') + $(if ($e) { @('-Effort', $e) } else { @() })
        $vibeEff[$e] = (& pwsh -NoProfile -File $worker @dryArgs | Out-String) | ConvertFrom-Json
    }
    $thinkOf = { param($d) $a = @($d.args); $k = [Array]::IndexOf($a, '--thinking'); if ($k -ge 0) { $a[$k + 1] } else { $null } }
    Check 'dry run vibe: default effort is low, medium maps to low, xhigh to max, high stays (never medium)' ((& $thinkOf $vibeEff['']) -eq 'low' -and (& $thinkOf $vibeEff['medium']) -eq 'low' -and (& $thinkOf $vibeEff['xhigh']) -eq 'max' -and (& $thinkOf $vibeEff['high']) -eq 'high' -and $vibeEff['medium'].effort -eq 'low')
    Set-Content -LiteralPath (Join-Path $fakeDir 'vibe.cmd') -Value ('@pwsh -NoProfile -File "' + (Join-Path $testRoot 'fake-vibe.ps1') + '" %*') -Encoding ASCII
    Set-Content -LiteralPath (Join-Path $testRoot 'fake-vibe.ps1') -Encoding UTF8 -Value @'
$i = [Array]::IndexOf($args, '--output-dir')
$dir = $args[$i + 1]
$p = $args[[Array]::IndexOf($args, '--prompt-file') + 1]
$seen = Test-Path -LiteralPath $p
'{"outcome":"success","stop_reason":"end_turn","usage":{"prompt_tokens":1200,"completion_tokens":80},"cost_usd":0,"exit_code":0}' | Set-Content -LiteralPath (Join-Path $dir 'export.json')
if ($env:FAKE_VIBE_DENY) { 1..2 | ForEach-Object { [Console]::Error.WriteLine('Tool call denied: grep (needs approval, which a headless run cannot give)') }; [Console]::Error.WriteLine('Tool call denied: file_system.bash (needs approval, which a headless run cannot give)') }
[Console]::Out.Write((@{ response = "vibe says hi (prompt file seen: $seen)" } | ConvertTo-Json -Compress))
exit ([int]$env:FAKE_VIBE_EXIT)
'@
    $env:PATH = "$fakeDir;$oldPath"; $env:AI_SHELL_AUDIT_DIR = (Join-Path $auditRoot 'vibe'); $env:AI_CALLER = 'test-ai'; $env:FAKE_VIBE_EXIT = '0'
    Remove-Item Env:AI_CALL_DEPTH -ErrorAction SilentlyContinue
    $vibeRun = (& pwsh -NoProfile -File $worker -Target vibe -Worktree $worktree -PromptFile $promptFile -TimeoutSec 120 | Out-String) | ConvertFrom-Json
    $vibeRecs = @(Get-AuditRecords (Join-Path $auditRoot 'vibe'))
    Check 'vibe worker: audit record has usage and cost from export.json, answer from the JSON' ($vibeRun.ok -eq $true -and $vibeRecs.Count -eq 1 -and $vibeRecs[0].target -eq 'vibe' -and $vibeRecs[0].via -eq 'worker' -and $vibeRecs[0].usage.inputTokens -eq 1200 -and $vibeRecs[0].usage.outputTokens -eq 80 -and $vibeRecs[0].usage.totalTokens -eq 1280 -and $vibeRecs[0].usage.costUsd -eq 0 -and (Get-Content -Raw -LiteralPath $vibeRun.lastMessageFile) -match 'prompt file seen: True') ($vibeRun | ConvertTo-Json -Compress)
    $env:FAKE_VIBE_EXIT = '3'
    $vibeFail = (& pwsh -NoProfile -File $worker -Target vibe -Worktree $worktree -PromptFile $promptFile -TimeoutSec 120 | Out-String) | ConvertFrom-Json
    Check 'vibe worker: exit 3 (time limit) is reported as failure' ($vibeFail.ok -eq $false -and $vibeFail.exitCode -eq 3)
    $env:FAKE_VIBE_EXIT = '3'; $env:FAKE_VIBE_DENY = '1'
    $vibeDeny = (& pwsh -NoProfile -File $worker -Target vibe -Worktree $worktree -PromptFile $promptFile -TimeoutSec 120 | Out-String) | ConvertFrom-Json
    $denyReply = Get-Content -Raw -LiteralPath $vibeDeny.lastMessageFile
    Check 'vibe worker: calls rejected by the headless approval are counted in the error and the reply file' ($vibeDeny.ok -eq $false -and $vibeDeny.error -match '3 tool call\(s\) rejected' -and $vibeDeny.error -match 'grep x2' -and $vibeDeny.error -match 'file_system\.bash x1' -and $vibeDeny.error -match 'outcome=success' -and $denyReply -match '^\[worker note' -and $denyReply -notmatch 'Tool call denied:' -and $denyReply -match 'vibe says hi') ($vibeDeny | ConvertTo-Json -Compress)
    Remove-Item Env:FAKE_VIBE_EXIT, Env:FAKE_VIBE_DENY -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath (Join-Path $worktree '.ai-worker-vibe-last.md') -ErrorAction SilentlyContinue   # the worker's reply file would block the worktree cleanup

    $dryDir = Join-Path $auditRoot 'dry-run'
    $dry = Invoke-Worker $worktree $dryDir '0' -DryRun
    Check 'dry run writes no audit record' ($dry.Json.dryRun -eq $true -and @(Get-AuditRecords $dryDir).Count -eq 0) $dry.Output

    $plainDir = Join-Path $auditRoot 'plain-worktree'
    $plain = Invoke-Worker $plainWorktree $plainDir '0'
    Check 'plain folder is refused before launch and writes no record' ($plain.Json.ok -eq $false -and $plain.Json.error -eq 'not a git worktree' -and @(Get-AuditRecords $plainDir).Count -eq 0) $plain.Output

    $auditFiles = @(Get-ChildItem -LiteralPath $auditRoot -File -Recurse)
    $hasSecret = @($auditFiles | Where-Object { (Get-Content -LiteralPath $_.FullName -Raw) -match 'SECRET-MARK-12345' }).Count -gt 0
    Check 'prompt marker is absent from every audit file' (-not $hasSecret)
}
finally {
    if ($worktreeCreated -and (Test-Path -LiteralPath $worktree)) {
        Invoke-GatedGit -Root $repoRoot -GitArgs 'worktree', 'remove', '--force', $worktree | Out-Null
        Invoke-GatedGit -Root $repoRoot -GitArgs 'branch', '-d', $branch | Out-Null
    }
    Remove-Item Env:FAKE_CODEX_EXIT -ErrorAction SilentlyContinue
    if ($null -eq $oldPath) { Remove-Item Env:PATH -ErrorAction SilentlyContinue } else { $env:PATH = $oldPath }
    if ($null -eq $oldAuditDir) { Remove-Item Env:AI_SHELL_AUDIT_DIR -ErrorAction SilentlyContinue } else { $env:AI_SHELL_AUDIT_DIR = $oldAuditDir }
    if ($null -eq $oldCaller) { Remove-Item Env:AI_CALLER -ErrorAction SilentlyContinue } else { $env:AI_CALLER = $oldCaller }
    if ($null -eq $oldDepth) { Remove-Item Env:AI_CALL_DEPTH -ErrorAction SilentlyContinue } else { $env:AI_CALL_DEPTH = $oldDepth }
    Remove-Item -LiteralPath $testRoot -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failures -gt 0) { Write-Host "$failures check(s) FAILED"; exit 1 }
Write-Host 'All checks passed'
