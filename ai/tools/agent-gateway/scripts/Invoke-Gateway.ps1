# Calls the running agent-gateway server (see Install-Autostart.ps1) and prints its JSON answer.
#   .\scripts\Invoke-Gateway.ps1 -Path /status
#   .\scripts\Invoke-Gateway.ps1 -Path /run -Body '{"combo":"codex-pool","prompt":"...","sensitivity":"internal"}'
#   .\scripts\Invoke-Gateway.ps1 -Path /fanout -BodyFile jobs.json
# Exit code: 0 on HTTP 2xx, 1 otherwise (the JSON body is still printed). If the server is down it says so.
# Who is calling: AI_CALLER and AI_CALL_DEPTH are sent as X-Ai-Caller and X-Ai-Depth. The server refuses /run and /fanout
# when the depth is 1 or more (an AI that was itself called must not call another AI), and logs the caller.
# Every /run and /fanout call also writes `cross-ai-call` records (no prompt text) to the shell audit log, the same file
# ask-ai.ps1 writes to: one per provider attempt that started (ok or failed, with the failure reason such as
# QuotaExhausted), or one with launched=false when no provider was reached. ai/tools/Get-AiUsageReport.ps1 reads them.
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

# The shared audit writer is ai/hooks/shell-audit-hook.ps1 (this folder is ai/tools/agent-gateway/scripts); without it auditing is skipped.
$auditHook = Join-Path $PSScriptRoot '..\..\..\hooks\shell-audit-hook.ps1'
$canAudit = $false
if ($method -eq 'POST' -and (Test-Path -LiteralPath $auditHook)) { try { . $auditHook; $canAudit = $true } catch { } }

$headers = @{ Authorization = "Bearer $token"; 'X-Ai-Caller' = $(if ($env:AI_CALLER) { $env:AI_CALLER } else { 'unknown' }) }
if ($null -ne $env:AI_CALL_DEPTH -and $env:AI_CALL_DEPTH -ne '') { $headers['X-Ai-Depth'] = $env:AI_CALL_DEPTH }

# One record per provider attempt that really started (ok or failed), so a report can count calls and quota errors per
# account; one record for a call that never reached a provider (refused, blocked by policy, server down). Prompt text is
# never written, only its length and a hash.
function Write-GatewayAudit([int]$HttpStatus, $Json, [string]$Fallback, [int]$Ms) {
    if (-not $canAudit) { return }
    try {
        $req = $null; try { $req = $Body | ConvertFrom-Json } catch { }   # not $body: PowerShell names are case-insensitive and would shadow the parameter
        $sha = ([BitConverter]::ToString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes([string]$Body))) -replace '-', '').ToLowerInvariant()
        $caller = if ($env:AI_CALLER) { $env:AI_CALLER } else { 'unknown' }
        $depth = if ($env:AI_CALL_DEPTH) { [int]$env:AI_CALL_DEPTH } else { 0 }
        $units = @()   # each: Combo, Chars, Result (the run result object or $null)
        if ($Path -eq '/run') { $units += [pscustomobject]@{ Combo = $req.combo; Chars = ([string]$req.prompt).Length; Result = $Json } }
        elseif ($Json.results) {
            foreach ($job in $Json.results) {
                $src = @($req.jobs | Where-Object { $_.id -eq $job.id }) | Select-Object -First 1
                $units += [pscustomobject]@{ Combo = $src.combo; Chars = ([string]$src.prompt).Length; Result = $job.result }
            }
        }
        else { $units += [pscustomobject]@{ Combo = 'fanout'; Chars = ([string]$Body).Length; Result = $null } }
        foreach ($u in $units) {
            $launched = @($u.Result.attempts | Where-Object { $_.outcome -in 'ok', 'failed' })
            $rows = @()
            foreach ($a in $launched) {
                $isOk = $a.outcome -eq 'ok'
                $usage = $null
                if ($isOk -and $u.Result.usage) { $usage = [ordered]@{ totalTokens = ([long]$u.Result.usage.inputTokens + [long]$u.Result.usage.outputTokens); costUsd = $u.Result.usage.reportedCostUsd } }
                $rows += [ordered]@{ target = [string]$a.connection; launched = $true; ok = $isOk; error = $(if ($isOk) { $null } else { [string]$a.detail }); durationMs = [int]$a.milliseconds; usage = $usage }
            }
            if ($rows.Count -eq 0) {
                $why = if ($u.Result -and $u.Result.policyBlocked) { 'policy-blocked' } elseif ($Fallback) { $Fallback } else { "http-$HttpStatus" }
                $rows += [ordered]@{ target = "gateway:$($u.Combo)"; launched = $false; ok = $false; error = $why; durationMs = $Ms; usage = $null }
            }
            foreach ($r in $rows) {
                Write-AuditRecord -Record ([ordered]@{
                        type = 'cross-ai-call'; ts = (Get-Date).ToString('o'); ai = $caller; target = $r.target; via = 'gateway'; combo = $u.Combo
                        launched = $r.launched; depth = $depth; ok = $r.ok; error = $r.error; exitCode = $null; durationMs = $r.durationMs
                        promptChars = $u.Chars; promptSha256 = $sha; usage = $r.usage
                    })
            }
        }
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
        Write-GatewayAudit ([int]$r.StatusCode) $j $(if ($j.error) { [string]$j.error } else { $null }) ([int]$sw.ElapsedMilliseconds)
    }
    Write-Output $r.Content
    exit $(if ($ok) { 0 } else { 1 })
} catch {
    Write-Output (@{ ok = $false; error = "Server not reachable on 127.0.0.1:$Port. Start it with: Start-ScheduledTask AgentGateway ($($_.Exception.Message))" } | ConvertTo-Json -Compress)
    if ($method -eq 'POST' -and $Path -in '/run', '/fanout') { Write-GatewayAudit 0 $null 'unreachable' ([int]$sw.ElapsedMilliseconds) }
    exit 1
}
