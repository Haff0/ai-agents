# Plan 067 Phase 2 test: runs ai/tools/ask-ai.ps1 as a real child process against a stub "AI CLI" (no model, no network).
# Usage: pwsh -NoProfile -File ai/tools/tests/Test-AskAi.ps1
# Run only when asked (ai/rules/build-test.md). It writes only under the system temp directory.
$ErrorActionPreference = 'Stop'
$ask = (Resolve-Path (Join-Path $PSScriptRoot '..\ask-ai.ps1')).Path
$pwsh = (Get-Process -Id $PID).Path
$work = Join-Path ([IO.Path]::GetTempPath()) ('ask-ai-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $work | Out-Null
$auditDir = Join-Path $work 'audit'
$env:AI_SHELL_AUDIT_DIR = $auditDir
Remove-Item Env:\AI_CALL_DEPTH -ErrorAction SilentlyContinue
$env:AI_CALLER = 'test'

$failures = 0
function Assert($name, [bool]$ok, $detail = '') {
    if ($ok) { Write-Host "PASS  $name" }
    else { Write-Host "FAIL  $name  $detail"; $script:failures++ }
}

# Stub CLI: STUB_MODE selects the behaviour; the prompt arrives on stdin (promptViaStdin = true).
$stub = Join-Path $work 'stub.ps1'
Set-Content -LiteralPath $stub -Encoding UTF8 -Value @'
$in = [Console]::In.ReadToEnd()
switch ($env:STUB_MODE) {
    'sleep' { Start-Sleep -Seconds 60 }
    'long'  { [Console]::Out.Write('x' * 50000) }
    'fail'  { [Console]::Error.Write('stub failed'); exit 3 }
    'depth' { [Console]::Out.Write("DEPTH=$($env:AI_CALL_DEPTH)") }
    'env'   { [Console]::Out.Write("OVERLAY=$($env:OVERLAY_VAR)") }
    'empty' { [Console]::Error.Write('tool was denied in headless mode') }
    'agyjson' { [Console]::Out.Write('{"status":"SUCCESS","response":"agy says hi\n"}') }
    'eventsjson' { [Console]::Out.WriteLine('{"type":"step_start","part":{}}'); [Console]::Out.WriteLine('{"type":"text","part":{"text":"first"}}'); [Console]::Out.WriteLine('{"type":"text","part":{"text":"second"}}'); [Console]::Out.WriteLine('{"type":"step_finish","part":{}}') }
    'cursorjson' { [Console]::Out.Write('{"type":"result","result":"cursor says hi"}') }
    'refusaljson' { [Console]::Out.Write('{"type":"result","subtype":"success","is_error":false,"result":"partial","stop_reason":"refusal","modelUsage":{"model-new":{},"model-old":{}}}') }
    'nest-scrubbed' {
        # Same chain, but this CLI drops AI_CALL_DEPTH from its environment (what a sandboxed shell might do).
        Remove-Item Env:\AI_CALL_DEPTH -ErrorAction SilentlyContinue
        $pw = (Get-Process -Id $PID).Path
        $o = & $pw -NoProfile -File $env:STUB_ASK -Target stub -PromptFile $env:STUB_PROMPT -RegistryPath $env:STUB_REG
        [Console]::Out.Write(($o | Out-String).Trim())
    }
    'nest'  {
        # The called AI tries to call another AI through ask-ai.ps1 (plan 067 Phase 4: A -> B -> A must stop).
        $pw = (Get-Process -Id $PID).Path
        $o = & $pw -NoProfile -File $env:STUB_ASK -Target stub -PromptFile $env:STUB_PROMPT -RegistryPath $env:STUB_REG
        [Console]::Out.Write(($o | Out-String).Trim())
    }
    default { [Console]::Out.Write("ARGS=$($args -join ' ')`nSTDIN=$in") }
}
'@

function New-Registry([hashtable]$Overrides = @{}) {
    $agent = [ordered]@{
        command = $pwsh; installCheck = 'stub'; nonInteractive = @('-NoProfile', '-File', $stub)
        readOnlyFlags = @('--read-only'); promptViaStdin = $true; outputFlags = @(); forbiddenFlags = @('--write')
        strengths = @('test'); costTier = 'unknown'; verified = $false
    }
    foreach ($k in $Overrides.Keys) { $agent[$k] = $Overrides[$k] }
    $path = Join-Path $work ('registry-' + [guid]::NewGuid().ToString('N') + '.json')
    ([ordered]@{ version = 1; maxCallDepth = 1; agents = [ordered]@{ stub = $agent } } | ConvertTo-Json -Depth 8) |
        Set-Content -LiteralPath $path -Encoding UTF8
    return $path
}

function New-Prompt([string]$Text, [string]$Name = 'prompt.txt') {
    $p = Join-Path $work $Name
    Set-Content -LiteralPath $p -Value $Text -Encoding UTF8
    return $p
}

# Returns @{ Code; Env } where Env is the parsed JSON envelope.
function Invoke-Ask([string]$Registry, [string]$Prompt, [string[]]$Extra = @(), [string]$Target = 'stub') {
    $out = & $pwsh -NoProfile -File $ask -Target $Target -PromptFile $Prompt -RegistryPath $Registry @Extra
    $code = $LASTEXITCODE
    $text = ($out | Out-String).Trim()
    $obj = $null
    try { $obj = $text | ConvertFrom-Json } catch { }
    return @{ Code = $code; Env = $obj; Raw = $text }
}

$reg = New-Registry
$prompt = New-Prompt 'Review this diff for off-by-one errors.'

# 1. Success: envelope shape, read-only flag passed, prompt delivered on stdin, exit 0.
$env:STUB_MODE = 'ok'
$r = Invoke-Ask $reg $prompt
Assert 'success: ok=true and exit 0' ($r.Code -eq 0 -and $r.Env.ok -eq $true) $r.Raw
Assert 'success: envelope has all fixed fields' (($r.Env.PSObject.Properties.Name -join ',') -eq 'ok,target,durationMs,summary,truncated,error,verified') $r.Raw
Assert 'success: read-only flag reached the CLI' ($r.Env.summary -match 'ARGS=.*--read-only') $r.Env.summary
Assert 'success: prompt arrived on stdin' ($r.Env.summary -match 'STDIN=Review this diff') $r.Env.summary
Assert 'success: verified=false is reported' ($r.Env.verified -eq $false)

# 1b. Plan 082: leanFlags.readOnly of the registry entry reach the CLI after the read-only flags; without them the call is unchanged.
$leanReg = New-Registry @{ leanFlags = [ordered]@{ readOnly = @('--lean-a', '--lean-b', 'two words') } }
$env:STUB_MODE = 'ok'
$r = Invoke-Ask $leanReg $prompt
Assert 'lean: registry leanFlags.readOnly reach the CLI' ($r.Env.ok -and $r.Env.summary -match 'ARGS=.*--read-only --lean-a --lean-b two words') $r.Raw
Assert 'lean: no leanFlags means no extra flags' ($r.Env.ok -and (Invoke-Ask $reg $prompt).Env.summary -notmatch 'lean') $r.Raw

# 2. Child process receives AI_CALL_DEPTH + 1.
$env:STUB_MODE = 'depth'
$r = Invoke-Ask $reg $prompt
Assert 'child gets AI_CALL_DEPTH=1' ($r.Env.summary -eq 'DEPTH=1') $r.Raw

# 3. Timeout: process is stopped and error is reported.
$env:STUB_MODE = 'sleep'
$sw = [Diagnostics.Stopwatch]::StartNew()
$r = Invoke-Ask $reg $prompt @('-TimeoutSec', '3')
Assert 'timeout: error=timeout, exit 1' ($r.Code -eq 1 -and $r.Env.error -eq 'timeout') $r.Raw
Assert 'timeout: returned well before the stub finished' ($sw.Elapsed.TotalSeconds -lt 30) "$($sw.Elapsed.TotalSeconds)s"

# 4. Output too long: truncated to -MaxOutputChars.
$env:STUB_MODE = 'long'
$r = Invoke-Ask $reg $prompt @('-MaxOutputChars', '1000')
Assert 'long output: truncated=true and length 1000' ($r.Env.truncated -eq $true -and $r.Env.summary.Length -eq 1000) "len=$($r.Env.summary.Length)"

# 5. CLI failure: non-zero exit becomes ok=false with the exit code.
$env:STUB_MODE = 'fail'
$r = Invoke-Ask $reg $prompt
Assert 'cli failure: error=exit-3' ($r.Code -eq 1 -and $r.Env.error -eq 'exit-3' -and $r.Env.summary -match 'stub failed') $r.Raw

# 6. Nesting: AI_CALL_DEPTH=1 is refused and the stub never runs.
$env:STUB_MODE = 'ok'
$env:AI_CALL_DEPTH = '1'
$r = Invoke-Ask $reg $prompt
Remove-Item Env:\AI_CALL_DEPTH
Assert 'nesting: AI_CALL_DEPTH=1 refused' ($r.Code -eq 1 -and $r.Env.error -eq 'depth-exceeded' -and $r.Env.summary -notmatch 'ARGS=') $r.Raw
$env:AI_CALL_DEPTH = 'abc'
$r = Invoke-Ask $reg $prompt
Remove-Item Env:\AI_CALL_DEPTH
Assert 'nesting: unparsable AI_CALL_DEPTH fails closed' ($r.Env.error -eq 'depth-exceeded') $r.Raw

# 7. Secret in the prompt is masked before it reaches the CLI, and is not in the answer or the audit log.
$secret = 'sk-' + 'A1b2C3d4E5f6G7h8I9j0K1l2M3'
$secretPrompt = New-Prompt "Use key $secret to call the API." 'secret-prompt.txt'
$r = Invoke-Ask $reg $secretPrompt
Assert 'secret: masked in what the CLI received' ($r.Env.ok -and $r.Env.summary -notmatch [regex]::Escape($secret) -and $r.Env.summary -match '\[REDACTED\]') $r.Raw
$auditText = (Get-ChildItem -LiteralPath $auditDir -Filter *.jsonl | Get-Content -Raw) -join "`n"
Assert 'secret: absent from the audit log' ($auditText -notmatch [regex]::Escape($secret))

# 8. Blocked paths are refused without reading them.
$r = Invoke-Ask $reg (Join-Path $work '.env')
Assert 'blocked: .env file name' ($r.Env.error -eq 'sensitive-file') $r.Raw
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
$docsDir = (Get-Content -Raw -LiteralPath (Join-Path $repoRoot 'ai\project.json') | ConvertFrom-Json).paths.docsDir
$r = Invoke-Ask $reg (Join-Path $repoRoot "$docsDir\temp\does-not-exist.txt")
Assert 'blocked: path under a Read deny rule of .claude/settings.json' ($r.Env.error -eq 'blocked-path') $r.Raw
$r = Invoke-Ask $reg (Join-Path $work 'missing.txt')
Assert 'missing prompt file' ($r.Env.error -eq 'prompt-missing') $r.Raw

# 9. Registry safety checks.
$r = Invoke-Ask (New-Registry @{ readOnlyFlags = @() }) $prompt
Assert 'registry: no read-only flags is refused' ($r.Env.error -eq 'no-read-only-mode') $r.Raw
$r = Invoke-Ask (New-Registry @{ readOnlyFlags = @('--read-only', '--write') }) $prompt
Assert 'registry: forbidden flag is refused' ($r.Env.error -eq 'forbidden-flag') $r.Raw
$r = Invoke-Ask (New-Registry @{ command = 'definitely-not-an-installed-cli-067' }) $prompt
Assert 'registry: missing executable' ($r.Env.error -eq 'not-installed') $r.Raw
$r = Invoke-Ask $reg $prompt -Target 'nope'
Assert 'registry: unknown target' ($r.Env.error -eq 'unknown-target') $r.Raw
$long = New-Prompt ('a' * 7000) 'long-prompt.txt'
$r = Invoke-Ask (New-Registry @{ promptViaStdin = $null }) $long
Assert 'argv: long prompt refused when stdin is not confirmed' ($r.Env.error -eq 'prompt-too-long-for-argv') $r.Raw

# 9b. Chain A -> B -> A: the stub (B) calls ask-ai.ps1 again; the inner call must be refused at the second level.
$env:STUB_MODE = 'nest'
$env:STUB_ASK = $ask; $env:STUB_PROMPT = $prompt; $env:STUB_REG = $reg
$r = Invoke-Ask $reg $prompt
$inner = $null
try { $inner = $r.Env.summary | ConvertFrom-Json } catch { }
Assert 'chain: outer call succeeds' ($r.Code -eq 0 -and $r.Env.ok -eq $true) $r.Raw
Assert 'chain: inner call refused with depth-exceeded' ($null -ne $inner -and $inner.ok -eq $false -and $inner.error -eq 'depth-exceeded') $r.Env.summary
Assert 'chain: refusal message is explicit and the inner CLI never ran' ($null -ne $inner -and $inner.summary -match 'AI_CALL_DEPTH=1' -and $inner.summary -notmatch 'ARGS=') $r.Env.summary

# 9c. Chain with the environment variable scrubbed: the process-tree guard must still stop it.
$env:STUB_MODE = 'nest-scrubbed'
$r = Invoke-Ask $reg $prompt
$inner = $null
try { $inner = $r.Env.summary | ConvertFrom-Json } catch { }
Assert 'scrubbed chain: outer call succeeds' ($r.Code -eq 0 -and $r.Env.ok -eq $true) $r.Raw
Assert 'scrubbed chain: inner call refused by the ancestor check' ($null -ne $inner -and $inner.error -eq 'depth-exceeded' -and $inner.summary -match 'Ancestor process') $r.Env.summary
Remove-Item Env:\STUB_ASK, Env:\STUB_PROMPT, Env:\STUB_REG
$env:STUB_MODE = 'ok'

# 9d. No false positive: a shell that merely mentions ask-ai.ps1 in -Command text is not an ancestor instance.
$cmdText = "& '$pwsh' -NoProfile -File '$ask' -Target stub -PromptFile '$prompt' -RegistryPath '$reg'"
$out = & $pwsh -NoProfile -Command $cmdText
$wrapped = $null
try { $wrapped = ($out | Out-String).Trim() | ConvertFrom-Json } catch { }
Assert 'no false positive: call launched from a -Command shell is allowed' ($null -ne $wrapped -and $wrapped.ok -eq $true) ($out | Out-String)

# 9d2. JSON answers of agy (`response`) and cursor-agent/claude (`result`); an exit-0 call without text is an error.
$jsonReg = New-Registry @{ outputFlags = @('--output-format', 'json') }
$env:STUB_MODE = 'agyjson'
$r = Invoke-Ask $jsonReg $prompt
Assert 'json: agy response field is the answer' ($r.Env.ok -and $r.Env.summary -eq 'agy says hi') $r.Raw
$env:STUB_MODE = 'cursorjson'
$r = Invoke-Ask $jsonReg $prompt
Assert 'json: result field is the answer' ($r.Env.ok -and $r.Env.summary -eq 'cursor says hi') $r.Raw
$env:STUB_MODE = 'refusaljson'
$r = Invoke-Ask $jsonReg $prompt
Assert 'json: stop_reason refusal is error=model-declined, not an answer' ($r.Code -eq 1 -and $r.Env.ok -eq $false -and $r.Env.error -eq 'model-declined') $r.Raw
$env:STUB_MODE = 'eventsjson'
$r = Invoke-Ask $jsonReg $prompt
Assert 'json: line-per-event output (opencode) joins the text events' ($r.Env.ok -and $r.Env.summary -eq "first`nsecond") $r.Raw
$env:STUB_MODE = 'empty'
$r = Invoke-Ask $reg $prompt
Assert 'empty answer: exit 0 without text is error=empty-answer with the stderr text' ($r.Code -eq 1 -and $r.Env.error -eq 'empty-answer' -and $r.Env.summary -match 'denied') $r.Raw
$env:STUB_MODE = 'ok'

# 9e. Machine overlay (registry.local.json): an account extends a registry entry and changes only how it is launched.
function New-Local([hashtable]$Targets) {
    $p = Join-Path $work ('local-' + [guid]::NewGuid().ToString('N') + '.json')
    ([ordered]@{ version = 1; targets = $Targets } | ConvertTo-Json -Depth 8) | Set-Content -LiteralPath $p -Encoding UTF8
    return $p
}
$env:STUB_MODE = 'env'
$local = New-Local @{ 'stub-work' = @{ extends = 'stub'; env = @{ OVERLAY_VAR = 'hello' } } }
$r = Invoke-Ask $reg $prompt @('-LocalRegistryPath', $local) -Target 'stub-work'
Assert 'overlay: account extends a registry entry and its env reaches the CLI' ($r.Code -eq 0 -and $r.Env.summary -eq 'OVERLAY=hello') $r.Raw
Assert 'overlay: envelope reports the account name as target' ($r.Env.target -eq 'stub-work') $r.Raw
$env:STUB_MODE = 'ok'
$local = New-Local @{ 'stub-work' = @{ extends = 'stub'; readOnlyFlags = @('--write'); forbiddenFlags = @() } }
$r = Invoke-Ask $reg $prompt @('-LocalRegistryPath', $local) -Target 'stub-work'
Assert 'overlay: flag fields in the machine file are ignored' ($r.Env.ok -and $r.Env.summary -match '--read-only' -and $r.Env.summary -notmatch '--write') $r.Raw
$local = New-Local @{ 'stub-work' = @{ extends = 'stub'; command = 'definitely-not-an-installed-cli-067' } }
$r = Invoke-Ask $reg $prompt @('-LocalRegistryPath', $local) -Target 'stub-work'
Assert 'overlay: command override is used' ($r.Env.error -eq 'not-installed') $r.Raw
$local = New-Local @{ 'stub-work' = @{ extends = 'stub'; command = '..\evil' } }
$r = Invoke-Ask $reg $prompt @('-LocalRegistryPath', $local) -Target 'stub-work'
Assert 'overlay: command must be a bare executable name' ($r.Env.error -eq 'invalid-local-target') $r.Raw
$local = New-Local @{ 'stub-work' = @{ extends = 'stub'; env = @{ AI_CALL_DEPTH = '0' } } }
$r = Invoke-Ask $reg $prompt @('-LocalRegistryPath', $local) -Target 'stub-work'
Assert 'overlay: env may not touch AI_CALL_DEPTH' ($r.Env.error -eq 'invalid-local-target') $r.Raw
$local = New-Local @{ 'stub-work' = @{ extends = 'no-such-base' } }
$r = Invoke-Ask $reg $prompt @('-LocalRegistryPath', $local) -Target 'stub-work'
Assert 'overlay: unknown base entry is refused' ($r.Env.error -eq 'unknown-target') $r.Raw
$r = Invoke-Ask $reg $prompt -Target 'stub-work'
Assert 'overlay: not read when only -RegistryPath is given' ($r.Env.error -eq 'unknown-target') $r.Raw

# 10. Every call and refusal wrote one audit record, none of them containing prompt text.
$records = @(Get-ChildItem -LiteralPath $auditDir -Filter *.jsonl | Get-Content | Where-Object { $_ } | ForEach-Object { $_ | ConvertFrom-Json })
Assert 'audit: records are cross-ai-call type' (($records | Where-Object { $_.type -ne 'cross-ai-call' }).Count -eq 0 -and $records.Count -ge 15) "count=$($records.Count)"
Assert 'audit: prompt text is not stored' (($auditText + ($records | ConvertTo-Json -Depth 4)) -notmatch 'off-by-one') 'prompt text found in audit'
$expectedCheck = if ($IsWindows) { 'clear' } else { 'unavailable' }
$okRecord = $records | Where-Object { $_.ok -eq $true } | Select-Object -First 1
Assert 'audit: ancestorCheck is recorded' ($okRecord.ancestorCheck -eq $expectedCheck) "got $($okRecord.ancestorCheck)"
Assert 'audit: ai field comes from AI_CALLER' (($records | Select-Object -First 1).ai -eq 'test')

Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
if ($failures -gt 0) { Write-Host "$failures check(s) FAILED"; exit 1 }
Write-Host 'All checks passed'
