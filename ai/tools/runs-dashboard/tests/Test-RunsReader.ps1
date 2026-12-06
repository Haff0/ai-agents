param()
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '..\server\RunsReader.csproj'
$fixtures = Join-Path $PSScriptRoot 'fixtures'
$temp = Join-Path ([IO.Path]::GetTempPath()) ('runs-reader-' + [guid]::NewGuid().ToString('N'))
$runs = Join-Path $temp 'runs'
$token = 'test-token-for-runs-reader'
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$listener.Start(); $port = $listener.LocalEndpoint.Port; $listener.Stop()
$proc = $null
$passed = 0; $failed = 0
function Check([string]$name, [scriptblock]$action) {
    try { & $action; Write-Host "PASS $name" -ForegroundColor Green; $script:passed++ }
    catch { Write-Host "FAIL $name`: $($_.Exception.Message)" -ForegroundColor Red; $script:failed++ }
}
function Request([string]$path, [string]$bearer = $token, [string]$hostName = "127.0.0.1:$port", [string]$origin = '', [Microsoft.PowerShell.Commands.WebRequestSession]$session = $null, [string]$method = 'Get') {
    $headers = @{ Host = $hostName }
    if ($bearer) { $headers.Authorization = "Bearer $bearer" }
    if ($origin) { $headers.Origin = $origin }
    $request = @{ Uri = "http://127.0.0.1:$port$path"; Method = $method; Headers = $headers; SkipHttpErrorCheck = $true }
    if ($null -ne $session) { $request.WebSession = $session }
    Invoke-WebRequest @request
}
try {
    dotnet build $project -c Release
    if ($LASTEXITCODE -ne 0) { throw 'dotnet build failed.' }
    New-Item -ItemType Directory -Force -Path $runs | Out-Null
    Copy-Item (Join-Path $fixtures '*') $runs -Recurse -Force
    $env:AI_RUNS_DIR = $runs; $env:RUNS_DASHBOARD_TOKEN = $token; $env:RUNS_DASHBOARD_PORT = "$port"
    $readerDll = Join-Path (Split-Path $project) 'bin/Release/net10.0/RunsReader.dll'
    $proc = Start-Process dotnet -ArgumentList @($readerDll) -PassThru -WindowStyle Hidden
    $ready = $false
    for ($i=0; $i -lt 50; $i++) { try { $null = Invoke-WebRequest "http://127.0.0.1:$port/" -TimeoutSec 1; $ready = $true; break } catch { Start-Sleep -Milliseconds 100 } }
    if (-not $ready) { throw 'Reader did not start.' }
    Check 'no token returns 401' { if ((Request '/api/runs' '').StatusCode -ne 401) { throw 'Expected 401.' } }
    Check 'wrong token returns 401' { if ((Request '/api/runs' 'wrong').StatusCode -ne 401) { throw 'Expected 401.' } }
    Check 'evil Host returns 403' { if ((Request '/api/runs' $token 'evil.example').StatusCode -ne 403) { throw 'Expected 403.' } }
    Check 'evil Origin returns 403' { if ((Request '/api/runs' $token "127.0.0.1:$port" 'http://evil.example').StatusCode -ne 403) { throw 'Expected 403.' } }
    Check 'encoded traversal id returns 404' { if ((Request '/api/runs/..%2F..').StatusCode -ne 404) { throw 'Expected 404.' } }
    Check 'slash run id returns 404' { if ((Request '/api/runs/a%2Fb').StatusCode -ne 404) { throw 'Expected 404.' } }
    Check 'runs list contains fixtures' { $body=(Request '/api/runs').Content | ConvertFrom-Json; if ($body.runs.Count -ne 2) { throw "Expected 2 runs, got $($body.runs.Count)." } }
    Check 'activity limit and before paging' { $all=(Request '/api/runs/sample-run/activity?limit=3').Content | ConvertFrom-Json -DateKind String; $before=(Request ("/api/runs/sample-run/activity?limit=3&before=" + [uri]::EscapeDataString($all.items[0].ts))).Content | ConvertFrom-Json -DateKind String; if ($all.items.Count -ne 3 -or $before.items.Count -ne 3 -or -not $all.hasMore) { throw 'Paging values were incorrect.' } }
    $session = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
    Check 'session cookie authorizes GET' { $null = Request '/api/session' $token "127.0.0.1:$port" "http://localhost:$port" $session 'Post'; if (-not ($session.Cookies.GetCookies([uri]"http://127.0.0.1:$port/")['rd_session'])) { throw 'Session cookie missing.' }; if ((Request '/api/runs' '' "127.0.0.1:$port" '' $session).StatusCode -ne 200) { throw 'Cookie request did not work.' } }
    Check 'activity append emits SSE change within 2 seconds' {
        $client=[Net.Http.HttpClient]::new(); $client.DefaultRequestHeaders.Authorization=[Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer',$token); $response=$client.GetAsync("http://127.0.0.1:$port/api/stream",[Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult(); $stream=$response.Content.ReadAsStream(); $reader=[IO.StreamReader]::new($stream); Start-Sleep -Milliseconds 200; Add-Content -Encoding utf8 (Join-Path $runs 'sample-run/activity.jsonl') '{"ts":"2026-01-01T00:00:00Z","ai":"codex","category":"tool","tool":"test","target":"append"}'; $task=$reader.ReadLineAsync(); if (-not $task.Wait(2000)) { throw 'SSE timed out.' }; while ($task.Result -ne 'event: change' -and $task.Result -ne $null) { $task=$reader.ReadLineAsync(); if (-not $task.Wait(2000)) { throw 'SSE change event missing.' } }; if ($task.Result -ne 'event: change') { throw 'SSE change event missing.' }; $reader.Dispose(); $client.Dispose()
    }
}
catch { Write-Host "FAIL test setup: $($_.Exception.Message)" -ForegroundColor Red; $failed++ }
finally {
    if ($proc -and -not $proc.HasExited) { Stop-Process -Id $proc.Id -Force }
    Remove-Item Env:AI_RUNS_DIR,Env:RUNS_DASHBOARD_TOKEN,Env:RUNS_DASHBOARD_PORT -ErrorAction SilentlyContinue
    Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Host "Result: $passed passed, $failed failed"
if ($failed -gt 0) { exit 1 }


