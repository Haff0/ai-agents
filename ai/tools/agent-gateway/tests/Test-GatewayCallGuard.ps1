# Integration test of the caller and depth guard (plan 080 Phase 1). Starts its own gateway server on a spare port with
# a throw-away state file, usage log and token, and sends only requests that never reach a provider (refusals and a
# too-long prompt). Run only when asked (ai/rules/build-test.md); needs the project built in Release.
#   pwsh -NoProfile -File ai/tools/agent-gateway/tests/Test-GatewayCallGuard.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dll = Join-Path $root 'bin/Release/net10.0/agent-gateway.dll'
if (-not (Test-Path $dll)) { Write-Host "Build first: dotnet build $root/AgentGateway.csproj -c Release"; exit 2 }

$work = Join-Path ([IO.Path]::GetTempPath()) ('gateway-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $work | Out-Null
$usage = Join-Path $work 'usage.jsonl'
$cfg = Get-Content -Raw (Join-Path $root 'gateway.example.json') | ConvertFrom-Json
$cfg.Gateway | Add-Member -NotePropertyName StateFile -NotePropertyValue (Join-Path $work 'state.json') -Force
$cfg.Gateway | Add-Member -NotePropertyName UsageLogFile -NotePropertyValue $usage -Force
$cfgPath = Join-Path $work 'gateway.json'
$cfg | ConvertTo-Json -Depth 20 | Set-Content $cfgPath -Encoding UTF8

$port = Get-Random -Minimum 18700 -Maximum 18999
$token = 'test-token-' + [guid]::NewGuid().ToString('N')
$psi = New-Object Diagnostics.ProcessStartInfo
$psi.FileName = (Get-Command dotnet).Source
foreach ($a in @($dll, 'serve', '--port', "$port", '--config', $cfgPath)) { [void]$psi.ArgumentList.Add($a) }
$psi.UseShellExecute = $false; $psi.RedirectStandardError = $true; $psi.RedirectStandardOutput = $true
$psi.Environment['AGENT_GATEWAY_TOKEN'] = $token
$proc = [Diagnostics.Process]::Start($psi)

$failures = 0
function Assert($name, [bool]$ok, $detail = '') {
    if ($ok) { Write-Host "PASS  $name" } else { Write-Host "FAIL  $name  $detail"; $script:failures++ }
}
function Call([string]$Path, [string]$Body, [hashtable]$Headers = @{}, [switch]$NoToken) {
    $h = @{} + $Headers
    if (-not $NoToken) { $h['Authorization'] = "Bearer $token" }
    $method = if ($Body) { 'POST' } else { 'GET' }
    $r = Invoke-WebRequest -Uri "http://127.0.0.1:$port$Path" -Method $method -Body $Body -ContentType 'application/json' -Headers $h -SkipHttpErrorCheck -TimeoutSec 30
    $json = $null; try { $json = $r.Content | ConvertFrom-Json } catch { }
    [pscustomobject]@{ Status = [int]$r.StatusCode; Json = $json }
}
function Usage-Lines { if (Test-Path $usage) { @(Get-Content $usage | Where-Object { $_ } | ForEach-Object { $_ | ConvertFrom-Json }) } else { @() } }

try {
    $up = $false
    for ($i = 0; $i -lt 50 -and -not $up; $i++) {
        try { $up = (Call '/health' $null).Status -eq 200 } catch { Start-Sleep -Milliseconds 200 }
    }
    if (-not $up) { throw "server did not start: $($proc.StandardError.ReadToEnd())" }

    $run = '{"combo":"codex-pool","prompt":"hello","sensitivity":"public"}'
    $long = (@{ combo = 'codex-pool'; prompt = ('a' * 20001); sensitivity = 'public' } | ConvertTo-Json -Compress)

    Assert 'no token: 401' ((Call '/run' $run -NoToken).Status -eq 401)

    $r = Call '/run' $run @{ 'X-Ai-Caller' = 'test-caller'; 'X-Ai-Depth' = '1' }
    Assert 'depth 1: 403 depth-exceeded' ($r.Status -eq 403 -and $r.Json.error -eq 'depth-exceeded') "$($r.Status)"
    Assert 'depth abc: refused (fails closed)' ((Call '/run' $run @{ 'X-Ai-Depth' = 'abc' }).Status -eq 403)
    Assert 'depth -1: refused' ((Call '/run' $run @{ 'X-Ai-Depth' = '-1' }).Status -eq 403)
    Assert 'depth 1 on /fanout: refused' ((Call '/fanout' '{"jobs":[]}' @{ 'X-Ai-Depth' = '1' }).Status -eq 403)
    Assert 'depth 1 on /status: still answered' ((Call '/status' $null @{ 'X-Ai-Depth' = '1' }).Status -eq 200)

    $lines = Usage-Lines
    $ref = $lines | Where-Object { $_.refused -eq 'depth-exceeded' -and $_.caller -eq 'test-caller' } | Select-Object -First 1
    Assert 'usage log: refusal records the caller and endpoint' ($null -ne $ref -and $ref.endpoint -eq '/run' -and $ref.depth -eq 1) ($lines | ConvertTo-Json -Compress)

    # Depth 0 passes the guard; the prompt is too long, so nothing is sent to a provider.
    $r = Call '/run' $long @{ 'X-Ai-Caller' = 'test-caller'; 'X-Ai-Depth' = '0' }
    Assert 'depth 0: passes the guard (blocked later by policy, not by depth)' ($r.Status -eq 403 -and $r.Json.error -ne 'depth-exceeded') "$($r.Status) $($r.Json | ConvertTo-Json -Compress)"
    $r = Call '/run' $long @{ 'X-Ai-Caller' = 'bad name!' }
    $lines = Usage-Lines
    Assert 'usage log: run records the caller' (@($lines | Where-Object { $_.caller -eq 'test-caller' -and $_.policyBlocked -eq $true }).Count -ge 1)
    Assert 'usage log: invalid caller name is stored as unknown, missing depth means 0' (@($lines | Where-Object { $_.caller -eq 'unknown' -and $_.policyBlocked -eq $true }).Count -ge 1)
}
finally {
    if (-not $proc.HasExited) { $proc.Kill($true) }
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
if ($failures -gt 0) { Write-Host "$failures check(s) FAILED"; exit 1 }
Write-Host 'All checks passed'
