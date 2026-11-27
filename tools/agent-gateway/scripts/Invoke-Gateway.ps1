# Calls the running agent-gateway server (see Install-Autostart.ps1) and prints its JSON answer.
#   .\scripts\Invoke-Gateway.ps1 -Path /status
#   .\scripts\Invoke-Gateway.ps1 -Path /run -Body '{"combo":"codex-pool","prompt":"...","sensitivity":"internal"}'
#   .\scripts\Invoke-Gateway.ps1 -Path /fanout -BodyFile jobs.json
# Exit code: 0 on HTTP 2xx, 1 otherwise (the JSON body is still printed). If the server is down it says so.
# Who is calling: AI_CALLER and AI_CALL_DEPTH are sent as X-Ai-Caller and X-Ai-Depth. The server refuses /run and /fanout
# when the depth is 1 or more (an AI that was itself called must not call another AI), and logs the caller.
# Every /run and /fanout call also writes one `cross-ai-call` record (no prompt text) to the shell audit log, the same
# file ask-ai.ps1 writes to, so ai/tools/wezterm/Show-AiShellLog.ps1 shows both.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Path,
    [string]$Body,
    [string]$BodyFile,
    [int]$Port = $(if ($env:AGENT_GATEWAY_PORT) { [int]$env:AGENT_GATEWAY_PORT } else { 8765 })
)
$ErrorActionPreference = 'Stop'
$tokenFile = Join-Path $env:LOCALAPPDATA 'AgentGateway\token.txt'
$token = if ($env:AGENT_GATEWAY_TOKEN) { $env:AGENT_GATEWAY_TOKEN } elseif (Test-Path $tokenFile) { (Get-Content $tokenFile -Raw).Trim() } else { $null }
if (-not $token) { Write-Output '{"ok":false,"error":"No token yet: the server has never started. Run scripts/Install-Autostart.ps1."}'; exit 1 }
if ($BodyFile) { $Body = Get-Content $BodyFile -Raw }
$method = if ($Body) { 'POST' } else { 'GET' }

# The shared audit writer lives in the kit; without it (gateway used outside this workspace) auditing is skipped.
$auditHook = Join-Path $PSScriptRoot '..\..\..\ai\hooks\shell-audit-hook.ps1'
$canAudit = $false
if ($method -eq 'POST' -and (Test-Path -LiteralPath $auditHook)) { try { . $auditHook; $canAudit = $true } catch { } }

$headers = @{ Authorization = "Bearer $token"; 'X-Ai-Caller' = $(if ($env:AI_CALLER) { $env:AI_CALLER } else { 'unknown' }) }
if ($null -ne $env:AI_CALL_DEPTH -and $env:AI_CALL_DEPTH -ne '') { $headers['X-Ai-Depth'] = $env:AI_CALL_DEPTH }

function Write-GatewayAudit([bool]$Ok, $Error_, $Connection, [int]$Ms) {
    if (-not $canAudit) { return }
    try {
        $chars = 0; $combo = $null
        try {
            $b = $Body | ConvertFrom-Json
            if ($b.prompt) { $chars = ([string]$b.prompt).Length; $combo = $b.combo }
            elseif ($b.jobs) { foreach ($j in $b.jobs) { $chars += ([string]$j.prompt).Length }; $combo = 'fanout' }
        } catch { }
        $sha = [BitConverter]::ToString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes([string]$Body))) -replace '-', ''
        Write-AuditRecord -Record ([ordered]@{
                type = 'cross-ai-call'; ts = (Get-Date).ToString('o')
                ai = $(if ($env:AI_CALLER) { $env:AI_CALLER } else { 'unknown' })
                target = "gateway:$combo"; via = 'gateway'; connection = $Connection
                depth = $(if ($env:AI_CALL_DEPTH) { [int]$env:AI_CALL_DEPTH } else { 0 })
                ok = $Ok; error = $Error_; durationMs = $Ms; promptChars = $chars; promptSha256 = $sha.ToLowerInvariant()
            })
    } catch { [Console]::Error.WriteLine("Invoke-Gateway: audit record not written: $($_.Exception.Message)") }
}

$sw = [Diagnostics.Stopwatch]::StartNew()
try {
    $r = Invoke-WebRequest -Uri "http://127.0.0.1:$Port$Path" -Method $method -Body $Body -ContentType 'application/json' `
        -Headers $headers -SkipHttpErrorCheck -TimeoutSec 600
    $ok = $r.StatusCode -ge 200 -and $r.StatusCode -lt 300
    # Audit first: a caller that stops reading the output early (Select-Object -First 1) must not lose the record.
    if ($method -eq 'POST' -and $Path -in '/run', '/fanout') {
        $j = $null; try { $j = $r.Content | ConvertFrom-Json } catch { }
        $err = if ($ok) { $null } elseif ($j.error) { [string]$j.error } else { "http-$([int]$r.StatusCode)" }
        Write-GatewayAudit $ok $err $j.connection ([int]$sw.ElapsedMilliseconds)
    }
    Write-Output $r.Content
    exit $(if ($ok) { 0 } else { 1 })
} catch {
    Write-Output (@{ ok = $false; error = "Server not reachable on 127.0.0.1:$Port. Start it with: Start-ScheduledTask AgentGateway ($($_.Exception.Message))" } | ConvertTo-Json -Compress)
    if ($method -eq 'POST' -and $Path -in '/run', '/fanout') { Write-GatewayAudit $false 'unreachable' $null ([int]$sw.ElapsedMilliseconds) }
    exit 1
}
