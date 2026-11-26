# Calls the running agent-gateway server (see Install-Autostart.ps1) and prints its JSON answer.
#   .\scripts\Invoke-Gateway.ps1 -Path /status
#   .\scripts\Invoke-Gateway.ps1 -Path /run -Body '{"combo":"codex-pool","prompt":"...","sensitivity":"internal"}'
#   .\scripts\Invoke-Gateway.ps1 -Path /fanout -BodyFile jobs.json
# Exit code: 0 on HTTP 2xx, 1 otherwise (the JSON body is still printed). If the server is down it says so.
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
try {
    $r = Invoke-WebRequest -Uri "http://127.0.0.1:$Port$Path" -Method $method -Body $Body -ContentType 'application/json' `
        -Headers @{ Authorization = "Bearer $token" } -SkipHttpErrorCheck -TimeoutSec 600
    Write-Output $r.Content
    exit $(if ($r.StatusCode -ge 200 -and $r.StatusCode -lt 300) { 0 } else { 1 })
} catch {
    Write-Output (@{ ok = $false; error = "Server not reachable on 127.0.0.1:$Port. Start it with: Start-ScheduledTask AgentGateway ($($_.Exception.Message))" } | ConvertTo-Json -Compress)
    exit 1
}
