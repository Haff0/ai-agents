# Claude Code Stop hook (plan 084): remembers which session transcripts exist, so the daily-knowledge-distill
# routine can mine them with ai/tools/Get-SessionDigest.py. Records only session_id, transcript_path, cwd and a
# timestamp in %LOCALAPPDATA%\<kitName>\knowledge\sessions.jsonl (override: AI_KNOWLEDGE_DIR). Reads no transcript,
# never blocks (always exit 0), fail-open on every error. Keep compatible with Windows PowerShell 5.1.
try {
    $raw = [Console]::In.ReadToEnd()
    if ([string]::IsNullOrWhiteSpace($raw)) { exit 0 }
    $evt = $raw | ConvertFrom-Json
    if (-not $evt.transcript_path) { exit 0 }
    if ($evt.stop_hook_active) { exit 0 }

    $dir = $env:AI_KNOWLEDGE_DIR
    if (-not $dir) {
        $kitName = 'AiKit'
        $kitFile = Join-Path $PSScriptRoot '..\kit.json'
        if (Test-Path -LiteralPath $kitFile) {
            $k = (Get-Content -Raw -LiteralPath $kitFile | ConvertFrom-Json).kitName
            if ($k) { $kitName = $k }
        }
        $base = if ($env:LOCALAPPDATA) { $env:LOCALAPPDATA } else { [IO.Path]::GetTempPath() }
        $dir = Join-Path (Join-Path $base $kitName) 'knowledge'
    }
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }

    $line = [ordered]@{
        session_id      = [string]$evt.session_id
        transcript_path = [string]$evt.transcript_path
        cwd             = [string]$evt.cwd
        at              = (Get-Date).ToUniversalTime().ToString('o')
    } | ConvertTo-Json -Compress
    [IO.File]::AppendAllText((Join-Path $dir 'sessions.jsonl'), $line + "`n", (New-Object Text.UTF8Encoding($false)))
} catch { }
exit 0
