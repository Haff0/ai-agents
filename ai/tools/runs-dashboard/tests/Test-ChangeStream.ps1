param()
$ErrorActionPreference = 'Stop'

$project = Join-Path $PSScriptRoot '..\server\RunsReader.csproj'
$fixtures = Join-Path $PSScriptRoot 'fixtures'
$temp = Join-Path ([IO.Path]::GetTempPath()) ('runs-changestream-' + [guid]::NewGuid().ToString('N'))
$runs = Join-Path $temp 'runs'
$token = 'test-token-for-change-stream'

$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$listener.Start()
$port = $listener.LocalEndpoint.Port
$listener.Stop()

$proc = $null
$clients = @()
$responses = @()
$readers = @()
$passed = 0
$failed = 0

function Check([string]$name, [scriptblock]$action) {
    try {
        & $action
        Write-Host "PASS $name" -ForegroundColor Green
        $script:passed++
    }
    catch {
        Write-Host "FAIL $name`: $($_.Exception.Message)" -ForegroundColor Red
        $script:failed++
    }
}

function Read-NextChangeEvent([IO.StreamReader]$reader, [int]$timeoutMs) {
    $deadline = [DateTimeOffset]::UtcNow.AddMilliseconds($timeoutMs)
    $isChange = $false
    while ($true) {
        $remaining = [int]([Math]::Max(1, ($deadline - [DateTimeOffset]::UtcNow).TotalMilliseconds))
        $task = $reader.ReadLineAsync()
        if (-not $task.Wait($remaining)) { return $null }
        $line = $task.Result
        if ($null -eq $line) { return $null }
        if ($line -eq 'event: change') {
            $isChange = $true
            continue
        }
        if ($isChange -and $line.StartsWith('data: ')) {
            return ($line.Substring(6) | ConvertFrom-Json)
        }
        if ($line -eq '') {
            $isChange = $false
        }
    }
}

try {
    dotnet build $project -c Release
    if ($LASTEXITCODE -ne 0) { throw 'dotnet build failed.' }

    New-Item -ItemType Directory -Force -Path $runs | Out-Null
    Copy-Item (Join-Path $fixtures '*') $runs -Recurse -Force

    $env:AI_RUNS_DIR = $runs
    $env:RUNS_DASHBOARD_TOKEN = $token
    $env:RUNS_DASHBOARD_PORT = "$port"

    $readerDll = Join-Path (Split-Path $project) 'bin/Release/net10.0/RunsReader.dll'
    $proc = Start-Process dotnet -ArgumentList @($readerDll) -PassThru -WindowStyle Hidden

    $ready = $false
    for ($i = 0; $i -lt 50; $i++) {
        try {
            $null = Invoke-WebRequest "http://127.0.0.1:$port/" -TimeoutSec 1
            $ready = $true
            break
        }
        catch {
            Start-Sleep -Milliseconds 100
        }
    }
    if (-not $ready) { throw 'Reader did not start.' }

    for ($i = 0; $i -lt 3; $i++) {
        $client = [Net.Http.HttpClient]::new()
        $client.DefaultRequestHeaders.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $token)
        $response = $client.GetAsync("http://127.0.0.1:$port/api/stream", [Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
        $stream = $response.Content.ReadAsStream()
        $reader = [IO.StreamReader]::new($stream)
        $clients += $client
        $responses += $response
        $readers += $reader
    }

    Start-Sleep -Milliseconds 200

    $activityFile = Join-Path $runs 'sample-run/activity.jsonl'
    Add-Content -Encoding utf8 $activityFile '{"ts":"2026-01-01T00:00:01Z","ai":"codex","category":"tool","tool":"test","target":"write-1"}'
    Start-Sleep -Milliseconds 50
    Add-Content -Encoding utf8 $activityFile '{"ts":"2026-01-01T00:00:02Z","ai":"codex","category":"tool","tool":"test","target":"write-2"}'

    $sw = [Diagnostics.Stopwatch]::StartNew()
    Check 'all 3 SSE clients receive leading and trailing activity updates within 500ms' {
        for ($i = 0; $i -lt 3; $i++) {
            $events = @()
            for ($k = 0; $k -lt 2; $k++) {
                $remaining = [int]([Math]::Max(1, 500 - $sw.ElapsedMilliseconds))
                $evt = Read-NextChangeEvent -reader $readers[$i] -timeoutMs $remaining
                if ($null -eq $evt) {
                    throw "Client $i received only $($events.Count) change event(s) within 500ms."
                }
                if ($evt.runId -ne 'sample-run' -or $evt.kind -ne 'activity') {
                    throw "Client $i received unexpected event: $($evt | ConvertTo-Json -Compress)"
                }
                $events += $evt
            }
        }
    }
}
catch {
    Write-Host "FAIL test setup: $($_.Exception.Message)" -ForegroundColor Red
    $failed++
}
finally {
    foreach ($r in $readers) { if ($r) { $r.Dispose() } }
    foreach ($resp in $responses) { if ($resp) { $resp.Dispose() } }
    foreach ($c in $clients) { if ($c) { $c.Dispose() } }
    if ($proc -and -not $proc.HasExited) { Stop-Process -Id $proc.Id -Force }
    Remove-Item Env:AI_RUNS_DIR, Env:RUNS_DASHBOARD_TOKEN, Env:RUNS_DASHBOARD_PORT -ErrorAction SilentlyContinue
    Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "Result: $passed passed, $failed failed"
if ($failed -gt 0) { exit 1 }
