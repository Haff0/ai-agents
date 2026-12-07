param()
$ErrorActionPreference = 'Stop'
$server = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\server'))
$temp = Join-Path ([IO.Path]::GetTempPath()) ('runs-incremental-' + [guid]::NewGuid().ToString('N'))
$runs = Join-Path $temp 'runs'
$run = Join-Path $runs 'incremental-test'
$token = 'incremental-test-token'
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$listener.Start(); $port = $listener.LocalEndpoint.Port; $listener.Stop()
$proc = $null
$passed = 0
function Check([string]$name, [scriptblock]$action) {
    & $action
    Write-Host "PASS $name" -ForegroundColor Green
    $script:passed++
}
function Request([string]$path) {
    Invoke-RestMethod -Uri "http://127.0.0.1:$port$path" -Headers @{ Authorization = "Bearer $token" }
}
try {
    New-Item -ItemType Directory -Force -Path (Join-Path $run 'live') | Out-Null
    $activity = Join-Path $run 'activity.jsonl'
    $rows = 1..5000 | ForEach-Object { '{"ts":"2026-01-01T00:00:{0:D2}Z","ai":"codex","category":"tool","tool":"test","target":"row-{1}"}' -f ($_ % 60), $_ }
    [IO.File]::WriteAllLines($activity, $rows, [Text.UTF8Encoding]::new($false))
    Set-Content -Path (Join-Path $run 'state.json') -Value '{"updatedAt":"2026-01-01T00:00:00Z","status":"running"}' -Encoding utf8
    $env:AI_RUNS_DIR = $runs; $env:RUNS_DASHBOARD_TOKEN = $token; $env:RUNS_DASHBOARD_PORT = "$port"
    $project = Join-Path $temp 'IncrementalStoreHarness.csproj'
    $program = Join-Path $temp 'Program.cs'
    $output = Join-Path $temp 'out'
    @"
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup>
  <ItemGroup>
    <Compile Include="$server\ReaderOptions.cs" Link="ReaderOptions.cs" />
    <Compile Include="$server\RunsStore.cs" Link="RunsStore.cs" />
    <Compile Include="$server\IncrementalTailReader.cs" Link="IncrementalTailReader.cs" />
  </ItemGroup>
</Project>
"@ | Set-Content -Path $project -Encoding utf8
    @'
using RunsReader;
var options = new ReaderOptions(args[0], "", "", int.Parse(args[1]), "");
var store = new RunsStore(options);
var app = WebApplication.CreateBuilder().Build();
app.MapGet("/jsonl/{id}", (string id, HttpRequest request) =>
{
    long? offset = long.TryParse(request.Query["afterOffset"], out var parsed) ? parsed : null;
    var before = request.Query["before"].FirstOrDefault();
    var limit = int.TryParse(request.Query["limit"], out var parsedLimit) ? parsedLimit : 100;
    return Results.Json(store.Jsonl(id, "activity.jsonl", limit, before, offset));
});
app.MapGet("/live/{id}/{file}", (string id, string file, HttpRequest request) =>
{
    long? offset = long.TryParse(request.Query["offset"], out var parsed) ? parsed : null;
    var tail = int.TryParse(request.Query["tailChars"], out var parsedTail) ? parsedTail : 60000;
    return Results.Json(store.Live(id, file, tail, offset));
});
app.MapGet("/runs/{id}", (string id) => Results.Json(store.GetRun(id)));
app.Run($"http://127.0.0.1:{int.Parse(args[1])}");
'@ | Set-Content -Path $program -Encoding utf8
    dotnet build $project -c Release -o $output
    if ($LASTEXITCODE -ne 0) { throw 'dotnet build failed.' }
    $dll = Join-Path $output 'IncrementalStoreHarness.dll'
    $proc = Start-Process dotnet -ArgumentList @($dll, $runs, "$port") -PassThru -WindowStyle Hidden
    $ready = $false
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        try { $null = Request '/runs/incremental-test'; $ready = $true; break } catch { Start-Sleep -Milliseconds 100 }
    }
    if (-not $ready) { throw 'RunsReader did not start.' }
    Check 'initial 5000-line tail is clamped' {
        $response = Request '/jsonl/incremental-test?limit=100'
        if ($response.items.Count -ne 100 -or -not $response.hasMore) { throw 'Expected 100 tail rows and hasMore.' }
        $script:nextOffset = $response.nextOffset
        if ($null -eq $script:nextOffset) { throw 'Endpoint did not return nextOffset.' }
    }
    Check 'incremental JSONL returns appended complete rows' {
        Add-Content -Path $activity -Value '{"ts":"2026-01-02T00:00:00Z","ai":"codex","category":"tool","tool":"append","target":"new"}' -Encoding utf8
        $response = Request "/jsonl/incremental-test?limit=100&afterOffset=$script:nextOffset"
        if ($response.items.Count -ne 1 -or $response.items[0].target -ne 'new') { throw 'Incremental row was not returned.' }
    }
    Check 'partial JSONL line does not advance offset' {
        $offset = (Request "/jsonl/incremental-test?limit=100&afterOffset=$script:nextOffset").nextOffset
        Add-Content -Path $activity -NoNewline -Value '{"ts":"partial"}' -Encoding utf8
        $partial = Request "/jsonl/incremental-test?limit=100&afterOffset=$offset"
        if ($partial.nextOffset -ne $offset -or $partial.items.Count -ne 0) { throw 'Incomplete line advanced the cursor.' }
        Add-Content -Path $activity -Value '' -Encoding utf8
        $complete = Request "/jsonl/incremental-test?limit=100&afterOffset=$offset"
        if ($complete.items.Count -ne 1) { throw 'Completed line was not returned.' }
    }
    Check '120KB live log can be read incrementally' {
        $log = Join-Path $run 'live/executor.log'
        [IO.File]::WriteAllText($log, ('x' * 120000), [Text.UTF8Encoding]::new($false))
        $tail = Request '/live/incremental-test/executor.log?tailChars=60000'
        if ($tail.content.Length -ne 60000 -or $tail.content.StartsWith('...[truncated]')) { throw 'Initial live tail was truncated unexpectedly.' }
        $script:liveOffset = $tail.nextOffset
        $part = Request "/live/incremental-test/executor.log?tailChars=1000&offset=$($tail.nextOffset - 500)"
        if ($part.content.Length -ne 500) { throw 'Expected the remaining 500 live bytes.' }
    }
    Check 'truncated live log resets cursor' {
        $log = Join-Path $run 'live/executor.log'
        [IO.File]::WriteAllText($log, "short`n", [Text.UTF8Encoding]::new($false))
        $reset = Request "/live/incremental-test/executor.log?tailChars=1000&offset=$script:liveOffset"
        if (-not $reset.reset -or $reset.content -ne "short`n") { throw 'Live truncation did not return a reset tail.' }
    }
    Check 'truncated JSONL resets cursor' {
        [IO.File]::WriteAllText($activity, '{"ts":"reset","target":"only"}' + "`n", [Text.UTF8Encoding]::new($false))
        $response = Request "/jsonl/incremental-test?limit=100&afterOffset=$($script:nextOffset + 1000)"
        if (-not $response.reset -or $response.nextOffset -le 0) { throw 'Truncation did not report reset.' }
    }
    Check 'activity summary refreshes without state.json edits' {
        [IO.File]::WriteAllText($activity, "`n", [Text.UTF8Encoding]::new($false))
        $before = (Request '/runs/incremental-test').state.activityCount
        Add-Content -Path $activity -Value '{"ts":"2026-01-03T00:00:00Z","ai":"codex","category":"tool","tool":"counter","target":"counted"}' -Encoding utf8
        $after = Request '/runs/incremental-test'
        if ($after.state.activityCount -le $before -or $after.state.lastActivity.target -ne 'counted') { throw 'Activity summary did not advance.' }
    }
    Write-Host "Completed $passed incremental-store checks."
}
finally {
    if ($null -ne $proc -and -not $proc.HasExited) { Stop-Process -Id $proc.Id -Force }
    Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
}
