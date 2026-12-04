# Integration test of the /runs dashboard and read-only /api/runs* endpoints on agent-gateway.
# Starts an isolated gateway server on a spare port with a throwaway AI_RUNS_DIR and token.
# Run with: pwsh -NoProfile -File ai/tools/agent-gateway/tests/Test-GatewayRunsDashboard.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dll = Join-Path $root 'bin/Release/net10.0/agent-gateway.dll'
if (-not (Test-Path $dll)) { Write-Host "Build first: dotnet build $root/AgentGateway.csproj -c Release"; exit 2 }

$work = Join-Path ([IO.Path]::GetTempPath()) ('gateway-runs-test-' + [guid]::NewGuid().ToString('N'))
$runsDir = Join-Path $work 'runs'
$sampleDir = Join-Path $runsDir 'abc-789'
$liveDir = Join-Path $sampleDir 'live'
New-Item -ItemType Directory -Force -Path $liveDir | Out-Null

# Seed realistic run files
$utf8 = [Text.UTF8Encoding]::new($false)
[IO.File]::WriteAllText((Join-Path $runsDir '_active.json'), '{"runId":"abc-789","key":"ABC-789","updatedAt":"2026-12-04T08:00:00Z"}', $utf8)
[IO.File]::WriteAllText((Join-Path $sampleDir 'state.json'), '{"runId":"abc-789","key":"ABC-789","repo":"Demo","workflowStep":3,"step":"plan-ready","status":"plan-ready","updatedAt":"2026-12-04T08:05:00Z","needsDecision":{"required":true,"kind":"proposal-approval","summary":"Approve plan"}}', $utf8)
[IO.File]::WriteAllText((Join-Path $sampleDir 'events.jsonl'), "{`"ts`":`"2026-12-04T08:01:00Z`",`"phase`":`"plan`",`"status`":`"ok`",`"message`":`"Plan created.`"}`n", $utf8)
[IO.File]::WriteAllText((Join-Path $sampleDir 'activity.jsonl'), "{`"ts`":`"2026-12-04T08:00:30Z`",`"ai`":`"claude`",`"category`":`"read`",`"tool`":`"Read`",`"target`":`"src/App.cs`"}`n", $utf8)
[IO.File]::WriteAllText((Join-Path $sampleDir 'plan.md'), "# Plan for ABC-789`n1. Edit src/App.cs", $utf8)
[IO.File]::WriteAllText((Join-Path $liveDir '01-plan-agy.log'), "[out] Inspecting src/App.cs`n[out] Plan complete.`n", $utf8)

$cfg = Get-Content -Raw (Join-Path $root 'gateway.example.json') | ConvertFrom-Json
$cfg.Gateway | Add-Member -NotePropertyName StateFile -NotePropertyValue (Join-Path $work 'state.json') -Force
$cfg.Gateway | Add-Member -NotePropertyName UsageLogFile -NotePropertyValue (Join-Path $work 'usage.jsonl') -Force
$cfgPath = Join-Path $work 'gateway.json'
$cfg | ConvertTo-Json -Depth 20 | Set-Content $cfgPath -Encoding UTF8

$port = Get-Random -Minimum 18700 -Maximum 18999
$token = 'runs-test-' + [guid]::NewGuid().ToString('N')
$psi = New-Object Diagnostics.ProcessStartInfo
$psi.FileName = (Get-Command dotnet).Source
foreach ($a in @($dll, 'serve', '--port', "$port", '--config', $cfgPath)) { [void]$psi.ArgumentList.Add($a) }
$psi.UseShellExecute = $false; $psi.RedirectStandardError = $true; $psi.RedirectStandardOutput = $true
$psi.Environment['AGENT_GATEWAY_TOKEN'] = $token
$psi.Environment['AI_RUNS_DIR'] = $runsDir
$proc = [Diagnostics.Process]::Start($psi)

$failures = 0
function Check([string]$Name, [bool]$Ok, $Detail = '') {
    if ($Ok) { Write-Host "PASS  $Name" } else { Write-Host "FAIL  $Name  $Detail"; $script:failures++ }
}
function Get-Req([string]$Path, [switch]$NoToken) {
    $h = @{}
    if (-not $NoToken) { $h['Authorization'] = "Bearer $token" }
    $r = Invoke-WebRequest -Uri "http://127.0.0.1:$port$Path" -Method GET -Headers $h -SkipHttpErrorCheck -TimeoutSec 15
    $json = $null; try { $json = $r.Content | ConvertFrom-Json } catch { }
    [pscustomobject]@{ Status = [int]$r.StatusCode; Content = $r.Content; Json = $json }
}

try {
    $up = $false
    for ($i = 0; $i -lt 50 -and -not $up; $i++) {
        try { $up = (Get-Req '/health').Status -eq 200 } catch { Start-Sleep -Milliseconds 200 }
    }
    if (-not $up) { throw "server did not start: $($proc.StandardError.ReadToEnd())" }

    # 1. GET /runs serves static HTML shell without exposing data.
    $html = Get-Req '/runs' -NoToken
    Check 'GET /runs serves static HTML shell (200) without run data' ($html.Status -eq 200 -and $html.Content -match 'AI Jira Orchestrator' -and $html.Content -notmatch 'ABC-789')

    # 2. /api/runs requires bearer token.
    Check 'GET /api/runs without token returns 401' ((Get-Req '/api/runs' -NoToken).Status -eq 401)

    # 3. /api/runs lists seeded run and active run.
    $list = Get-Req '/api/runs'
    Check 'GET /api/runs lists seeded run and active pointer' ($list.Status -eq 200 -and $list.Json.ok -eq $true -and $list.Json.runs.Count -eq 1 -and $list.Json.runs[0].runId -eq 'abc-789' -and $list.Json.active.runId -eq 'abc-789') $list.Content

    # 4. /api/runs/{id}/activity, /events, /plan, /live/{file}.
    $act = Get-Req '/api/runs/abc-789/activity'
    Check 'GET /api/runs/abc-789/activity returns tool activity records' ($act.Status -eq 200 -and $act.Json.items.Count -eq 1 -and $act.Json.items[0].tool -eq 'Read') $act.Content

    $ev = Get-Req '/api/runs/abc-789/events'
    Check 'GET /api/runs/abc-789/events returns timeline events' ($ev.Status -eq 200 -and $ev.Json.items.Count -eq 1 -and $ev.Json.items[0].phase -eq 'plan') $ev.Content

    $pl = Get-Req '/api/runs/abc-789/plan'
    Check 'GET /api/runs/abc-789/plan returns plan.md content' ($pl.Status -eq 200 -and $pl.Json.exists -eq $true -and $pl.Json.content -match 'Edit src/App\.cs') $pl.Content

    $lv = Get-Req '/api/runs/abc-789/live/01-plan-agy.log'
    Check 'GET /api/runs/abc-789/live/01-plan-agy.log returns live stream log' ($lv.Status -eq 200 -and $lv.Json.exists -eq $true -and $lv.Json.content -match 'Plan complete') $lv.Content

    # 5. Path traversal and non-.log filenames rejected.
    Check 'path traversal on runId returns 404' ((Get-Req '/api/runs/..%2Fgateway.json').Status -eq 404)
    Check 'non-.log filename on live endpoint returns 404' ((Get-Req '/api/runs/abc-789/live/state.json').Status -eq 404)
}
finally {
    if (-not $proc.HasExited) { $proc.Kill($true) }
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
if ($failures -gt 0) { Write-Host "$failures check(s) FAILED"; exit 1 }
Write-Host 'All checks passed'
