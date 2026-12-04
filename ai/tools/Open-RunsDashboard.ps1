<#
.SYNOPSIS
  Opens the lightweight local Jira/Orchestrator live runs dashboard at http://127.0.0.1:8765/runs.
.DESCRIPTION
  Reads the AgentGateway bearer token from AGENT_GATEWAY_TOKEN or %LOCALAPPDATA%\AgentGateway\token.txt
  and passes it to the browser only via the URL fragment (#token=...), which is never sent over HTTP and
  is immediately stripped by the page into sessionStorage. Never prints the token.
.EXAMPLE
  pwsh -NoProfile -File ai/tools/Open-RunsDashboard.ps1
#>
[CmdletBinding()]
param(
    [int]$Port = 8765,
    [switch]$NoOpen
)
$ErrorActionPreference = 'Stop'

$token = $env:AGENT_GATEWAY_TOKEN
if ([string]::IsNullOrWhiteSpace($token)) {
    $tokenPath = Join-Path $env:LOCALAPPDATA 'AgentGateway\token.txt'
    if (Test-Path -LiteralPath $tokenPath -PathType Leaf) {
        $token = (Get-Content -Raw -Encoding UTF8 -LiteralPath $tokenPath).Trim()
    }
}
if ([string]::IsNullOrWhiteSpace($token)) {
    Write-Error 'AgentGateway token not found. Start AgentGateway first (ai/tools/agent-gateway/scripts/Install-Autostart.ps1 or agent-gateway.ps1 serve).'
    exit 1
}

$baseUrl = "http://127.0.0.1:$Port"
$healthy = $false
try {
    $r = Invoke-WebRequest -Uri "$baseUrl/health" -Headers @{ Authorization = "Bearer $token" } -TimeoutSec 3 -SkipHttpErrorCheck
    $healthy = ([int]$r.StatusCode -eq 200)
}
catch { $healthy = $false }

if (-not $healthy) {
    Write-Warning "AgentGateway does not appear to be listening on $baseUrl. Start or restart the AgentGateway scheduled task first."
}

$safeDisplayUrl = "$baseUrl/runs"
if ($NoOpen) {
    Write-Host "Dashboard URL: $safeDisplayUrl (run without -NoOpen to open authenticated in browser)"
    exit 0
}

$authUrl = "$safeDisplayUrl#token=$([Uri]::EscapeDataString($token))"
Start-Process $authUrl | Out-Null
Write-Host "Opened dashboard at $safeDisplayUrl"
