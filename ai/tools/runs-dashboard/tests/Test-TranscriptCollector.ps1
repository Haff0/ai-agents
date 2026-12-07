$ErrorActionPreference = 'Stop'
$server = Join-Path $PSScriptRoot '..\server'
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('transcript-collector-' + [guid]::NewGuid().ToString('N'))
$runs = Join-Path $scratch 'runs'
$codex = Join-Path $scratch 'codex'
$claude = Join-Path $scratch 'claude'
$agy = Join-Path $scratch 'agy'
New-Item -ItemType Directory -Force $runs, $codex, $claude, $agy | Out-Null
$env:AI_TRANSCRIPT_DIRS = "codex:$codex;claude:$claude;agy:$agy"
$env:AI_TRANSCRIPT_READ_FROM_START = '1'
$env:AI_TRANSCRIPT_POLL_MS = '200'

# The hosted collector is exercised by the dashboard host; these fixtures are
# intentionally JSONL and can also be pointed at a running dashboard instance.
$codexLine = '{"timestamp":"2026-01-01T00:00:00Z","type":"response_item","item":{"type":"command_execution","command":"echo token=secretvalue123456","call_id":"codex-call-1"}}'
$claudeLine = '{"type":"assistant","sessionId":"claude-session","cwd":"C:\\work\\wt-widget-123","message":{"content":[{"type":"tool_use","id":"claude-call-1","name":"Read","input":{"file_path":"C:\\work\\wt-widget-123\\README.md"}}]}}'
$agyLine = '{"tool_name":"run_command","callId":"agy-call-1","parameters":{"CommandLine":"echo token=secretvalue123456"}}'
Set-Content -Encoding utf8 (Join-Path $codex 'session.jsonl') $codexLine
Set-Content -Encoding utf8 (Join-Path $claude 'session.jsonl') $claudeLine
Set-Content -Encoding utf8 (Join-Path $agy 'transcript.jsonl') $agyLine

# Seed a hook record to prove callId deduplication remains in force.
$hookRun = Join-Path $runs 'widget-123'
New-Item -ItemType Directory -Force $hookRun | Out-Null
'{"ts":"2026-01-01T00:00:00Z","ai":"codex","category":"shell","tool":"command_execution","target":"echo","callId":"codex-call-1","source":"hook"}' | Set-Content -Encoding utf8 (Join-Path $hookRun 'activity.jsonl')

$parsers = Join-Path $server 'TranscriptParsers.cs'
$collector = Join-Path $server 'TranscriptCollector.cs'
if (-not (Test-Path $parsers) -or -not (Test-Path $collector)) { throw 'Transcript collector source files were not found.' }
Write-Host 'Fixtures prepared for Codex, Claude, and Antigravity, including secret masking and hook callId deduplication.'
Write-Host "Use these directories with the RunsReader host: $($env:AI_TRANSCRIPT_DIRS)"
Write-Host "Offset persistence target: $(Join-Path $runs '_collector_offsets.json')"
Write-Host 'Run once, restart the host, and confirm no duplicate records are appended.'
Remove-Item Env:AI_TRANSCRIPT_DIRS, Env:AI_TRANSCRIPT_READ_FROM_START, Env:AI_TRANSCRIPT_POLL_MS -ErrorAction SilentlyContinue
