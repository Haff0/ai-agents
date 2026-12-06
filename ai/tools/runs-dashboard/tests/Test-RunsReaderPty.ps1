param()
# Integration test for GET /api/runs/{id}/pty (WebSocket over ConPTY). Starts the reader against a temp runs root and always cleans up.
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '..\server\RunsReader.csproj'
$fixtures = Join-Path $PSScriptRoot 'fixtures'
$temp = Join-Path ([IO.Path]::GetTempPath()) ('runs-reader-pty-' + [guid]::NewGuid().ToString('N'))
$runs = Join-Path $temp 'runs'
$worktree = Join-Path $temp ('wt-' + [guid]::NewGuid().ToString('N').Substring(0, 12))
$auditDir = Join-Path $temp 'audit'
$token = 'test-token-for-runs-reader-pty'
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$listener.Start(); $port = $listener.LocalEndpoint.Port; $listener.Stop()
$origin = "http://127.0.0.1:$port"
$proc = $null
$seenShellPids = [Collections.Generic.HashSet[int]]::new()
$sockets = [Collections.Generic.List[object]]::new()
$passed = 0; $failed = 0
$ansi = [regex]'\x1b\[[0-9;?]*[ -/]*[@-~]|\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)|\x1b[()][A-Za-z0-9]|\x1b[=>]'

function Check([string]$name, [scriptblock]$action) {
    try { & $action; Write-Host "PASS $name" -ForegroundColor Green; $script:passed++ }
    catch { Write-Host "FAIL $name`: $($_.Exception.Message)" -ForegroundColor Red; $script:failed++ }
}

function Get-ShellChildren {
    # Shells started by the reader are its direct children.
    @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($proc.Id)" | Where-Object { $_.Name -in 'pwsh.exe', 'powershell.exe' })
}

function Connect-Pty([string]$runId, [string]$bearer = $token, [string]$originHeader = $origin, [string]$query = 'cols=300&rows=40', [Net.CookieContainer]$cookies = $null) {
    $ws = [Net.WebSockets.ClientWebSocket]::new()
    $ws.Options.CollectHttpResponseDetails = $true
    if ($bearer) { $ws.Options.SetRequestHeader('Authorization', "Bearer $bearer") }
    if ($originHeader) { $ws.Options.SetRequestHeader('Origin', $originHeader) }
    if ($null -ne $cookies) { $ws.Options.Cookies = $cookies }
    $client = @{ Ws = $ws; Buf = [byte[]]::new(8192); Pending = $null; Text = [Text.StringBuilder]::new(); Decoder = [Text.Encoding]::UTF8.GetDecoder(); Closed = $false; CloseStatus = $null; HttpStatus = $null }
    $uri = [uri]"ws://127.0.0.1:$port/api/runs/$runId/pty?$query"
    try { $null = $ws.ConnectAsync($uri, [Threading.CancellationToken]::None).GetAwaiter().GetResult() }
    catch { $client.HttpStatus = [int]$ws.HttpStatusCode; $client.Error = $_.Exception.Message; return $client }
    $script:sockets.Add($client)
    return $client
}

function Read-Pty($client, [int]$milliseconds) {
    $deadline = [DateTime]::UtcNow.AddMilliseconds($milliseconds)
    while (-not $client.Closed -and [DateTime]::UtcNow -lt $deadline) {
        if ($null -eq $client.Pending) { $client.Pending = $client.Ws.ReceiveAsync([ArraySegment[byte]]::new($client.Buf), [Threading.CancellationToken]::None) }
        $remaining = [int][Math]::Max(1, ($deadline - [DateTime]::UtcNow).TotalMilliseconds)
        if (-not $client.Pending.Wait([Math]::Min($remaining, 100))) { continue }
        $task = $client.Pending; $client.Pending = $null
        if ($task.IsFaulted -or $task.IsCanceled) { $client.Closed = $true; break }
        $result = $task.Result
        if ($result.MessageType -eq [Net.WebSockets.WebSocketMessageType]::Close) { $client.Closed = $true; $client.CloseStatus = $result.CloseStatus; break }
        $chars = [char[]]::new($result.Count + 4)
        $count = $client.Decoder.GetChars($client.Buf, 0, $result.Count, $chars, 0, $false)
        $null = $client.Text.Append($chars, 0, $count)
    }
}

function Wait-PtyText($client, [scriptblock]$predicate, [int]$milliseconds = 10000) {
    $deadline = [DateTime]::UtcNow.AddMilliseconds($milliseconds)
    while ([DateTime]::UtcNow -lt $deadline) {
        if (& $predicate (Get-PtyText $client)) { return $true }
        if ($client.Closed) { break }
        Read-Pty $client 200
    }
    return [bool](& $predicate (Get-PtyText $client))
}

function Get-PtyText($client) { $ansi.Replace($client.Text.ToString(), '') }

function Send-Pty($client, $payload) {
    $bytes = [Text.Encoding]::UTF8.GetBytes(($payload | ConvertTo-Json -Compress))
    $null = $client.Ws.SendAsync([ArraySegment[byte]]::new($bytes), [Net.WebSockets.WebSocketMessageType]::Text, $true, [Threading.CancellationToken]::None).GetAwaiter().GetResult()
}
function Send-PtyInput($client, [string]$text) { Send-Pty $client @{ type = 'input'; data = $text } }

function Close-Pty($client) {
    try {
        if ($client.Ws.State -eq [Net.WebSockets.WebSocketState]::Open) { $client.Ws.CloseOutputAsync([Net.WebSockets.WebSocketCloseStatus]::NormalClosure, 'bye', [Threading.CancellationToken]::None).Wait(2000) | Out-Null }
    } catch { }
    try { $client.Ws.Abort(); $client.Ws.Dispose() } catch { }
}

function Update-SeenShells { foreach ($child in Get-ShellChildren) { $null = $seenShellPids.Add([int]$child.ProcessId) } }

try {
    dotnet build $project -c Release
    if ($LASTEXITCODE -ne 0) { throw 'dotnet build failed.' }
    New-Item -ItemType Directory -Force -Path $runs, $worktree, $auditDir | Out-Null
    Copy-Item (Join-Path $fixtures '*') $runs -Recurse -Force
    $statePath = Join-Path $runs 'sample-run/state.json'
    $state = (Get-Content -LiteralPath $statePath -Raw) | ConvertFrom-Json
    $state.worktree = $worktree
    $state | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $statePath -Encoding utf8
    $env:AI_RUNS_DIR = $runs; $env:RUNS_DASHBOARD_TOKEN = $token; $env:RUNS_DASHBOARD_PORT = "$port"; $env:AI_SHELL_AUDIT_DIR = $auditDir
    $readerDll = Join-Path (Split-Path $project) 'bin/Release/net10.0/RunsReader.dll'
    $proc = Start-Process dotnet -ArgumentList @($readerDll) -PassThru -WindowStyle Hidden
    $ready = $false
    for ($i = 0; $i -lt 50; $i++) { try { $null = Invoke-WebRequest "http://127.0.0.1:$port/" -TimeoutSec 1; $ready = $true; break } catch { Start-Sleep -Milliseconds 100 } }
    if (-not $ready) { throw 'Reader did not start.' }
    $leaf = Split-Path $worktree -Leaf

    Check 'no auth refuses the upgrade and starts no shell' {
        $c = Connect-Pty 'sample-run' '' $origin
        if ($c.HttpStatus -notin 401, 403) { throw "Expected 401/403, got $($c.HttpStatus) ($($c.Error))." }
        Start-Sleep -Milliseconds 500
        if ((Get-ShellChildren).Count -ne 0) { throw 'A shell child process was started.' }
    }
    Check 'wrong token refuses the upgrade and starts no shell' {
        $c = Connect-Pty 'sample-run' 'wrong' $origin
        if ($c.HttpStatus -notin 401, 403) { throw "Expected 401/403, got $($c.HttpStatus)." }
        if ((Get-ShellChildren).Count -ne 0) { throw 'A shell child process was started.' }
    }
    Check 'wrong Origin refuses the upgrade and starts no shell' {
        $c = Connect-Pty 'sample-run' $token 'http://evil.example'
        if ($c.HttpStatus -ne 403) { throw "Expected 403, got $($c.HttpStatus)." }
        if ((Get-ShellChildren).Count -ne 0) { throw 'A shell child process was started.' }
    }
    Check 'missing Origin refuses the upgrade and starts no shell' {
        $c = Connect-Pty 'sample-run' $token ''
        if ($c.HttpStatus -ne 403) { throw "Expected 403, got $($c.HttpStatus)." }
        if ((Get-ShellChildren).Count -ne 0) { throw 'A shell child process was started.' }
    }
    Check 'unknown run returns 404' {
        $c = Connect-Pty 'no-such-run'
        if ($c.HttpStatus -ne 404) { throw "Expected 404, got $($c.HttpStatus)." }
        if ((Get-ShellChildren).Count -ne 0) { throw 'A shell child process was started.' }
    }

    $first = Connect-Pty 'sample-run'
    Check 'valid session connects' { if ($null -ne $first.HttpStatus -or $first.Ws.State -ne [Net.WebSockets.WebSocketState]::Open) { throw "Connect failed: $($first.Error)" } }
    Update-SeenShells

    Check 'Get-Location prints the run worktree within 10 seconds' {
        Send-PtyInput $first "Get-Location`r"
        $pattern = '(?s)Path\s+-{4}[^\r\n]*\s+[^\r\n]*' + [regex]::Escape($leaf)
        if (-not (Wait-PtyText $first { param($t) $t -match $pattern } 10000)) { throw "Worktree path not in output. Got: $((Get-PtyText $first))" }
        $null = Send-PtyInput $first "`$zz = 42; Write-Output ('OLD' + 'MARK' + `$zz)`r"
        if (-not (Wait-PtyText $first { param($t) $t -match 'OLDMARK42' } 10000)) { throw 'Marker command output missing.' }
    }
    Check 'resize message is accepted' {
        Send-Pty $first @{ type = 'resize'; cols = 200; rows = 50 }
        Send-Pty $first @{ type = 'bogus' }
        Send-PtyInput $first "Write-Output ('RESIZE' + 'OK' + [Console]::WindowWidth)`r"
        if (-not (Wait-PtyText $first { param($t) $t -match 'RESIZEOK200' } 10000)) { throw "Console width did not become 200. Got: $((Get-PtyText $first))" }
    }

    Close-Pty $first
    Start-Sleep -Milliseconds 300
    $second = Connect-Pty 'sample-run'
    Check 'reconnect replays the earlier output' {
        if ($null -ne $second.HttpStatus) { throw "Reconnect failed: $($second.Error)" }
        if (-not (Wait-PtyText $second { param($t) $t -match 'OLDMARK42' -and $t.Contains($leaf) } 5000)) { throw "Replay missing. Got: $((Get-PtyText $second))" }
    }
    Check 'same shell survived the reconnect' {
        Send-PtyInput $second "Write-Output ('ALIVE' + 'CHECK' + `$zz)`r"
        if (-not (Wait-PtyText $second { param($t) $t -match 'ALIVECHECK42' } 10000)) { throw 'Variable from the first connection is gone.' }
        if ($seenShellPids.Count -ne 1) { throw "Expected one shell process, saw $($seenShellPids.Count)." }
    }

    Check 'a new socket replaces the old one with a policy violation' {
        $session = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
        $null = Invoke-WebRequest "http://127.0.0.1:$port/api/session" -Method Post -Headers @{ Authorization = "Bearer $token"; Origin = $origin } -WebSession $session
        $jar = [Net.CookieContainer]::new()
        foreach ($cookie in $session.Cookies.GetCookies([uri]$origin)) { $jar.Add($cookie) }
        $third = Connect-Pty 'sample-run' '' $origin 'cols=300&rows=40' $jar
        if ($null -ne $third.HttpStatus) { throw "Cookie session was refused with $($third.HttpStatus)." }
        Read-Pty $second 3000
        if (-not $second.Closed) { throw 'Old socket was not closed.' }
        if ($second.CloseStatus -ne [Net.WebSockets.WebSocketCloseStatus]::PolicyViolation) { throw "Expected PolicyViolation, got $($second.CloseStatus)." }
        $script:third = $third
    }

    Check 'exit ends the session' {
        $null = Send-PtyInput $third "exit`r"
        Read-Pty $third 10000
        if (-not $third.Closed) { throw 'Socket stayed open after exit.' }
        if ($third.CloseStatus -ne [Net.WebSockets.WebSocketCloseStatus]::NormalClosure) { throw "Expected NormalClosure, got $($third.CloseStatus)." }
    }
    $fourth = Connect-Pty 'sample-run'
    Update-SeenShells
    Check 'a new connection after exit starts a fresh shell' {
        if ($null -ne $fourth.HttpStatus) { throw "Connect failed: $($fourth.Error)" }
        if ($seenShellPids.Count -ne 2) { throw "Expected a second shell process, saw $($seenShellPids.Count)." }
        Send-PtyInput $fourth "if (`$zz) { 'STA' + 'LE' } else { 'FRESH' + 'SHELL' }`r"
        if (-not (Wait-PtyText $fourth { param($t) $t -match 'FRESHSHELL' } 10000)) { throw "Fresh shell did not answer. Got: $((Get-PtyText $fourth))" }
        if ((Get-PtyText $fourth) -match 'OLDMARK|STALE') { throw 'Old output or state leaked into the new shell.' }
    }

    Check 'secret in a command is masked in the audit log' {
        Send-PtyInput $fourth "Write-Output password=hunter2secret`r"
        if (-not (Wait-PtyText $fourth { param($t) $t -match 'hunter2secret' } 10000)) { throw 'Command did not run.' }
    }
    Check 'audit file has a dashboard-shell record for Get-Location' {
        $deadline = [DateTime]::UtcNow.AddSeconds(5); $records = @()
        do {
            $records = @(Get-ChildItem $auditDir -Filter *.jsonl -ErrorAction SilentlyContinue | ForEach-Object { Get-Content -LiteralPath $_.FullName | Where-Object { $_.Trim() } | ForEach-Object { $_ | ConvertFrom-Json } })
            $hit = @($records | Where-Object { $_.type -eq 'dashboard-shell' -and $_.command -eq 'Get-Location' -and $_.runId -eq 'sample-run' })
            if ($hit.Count -gt 0) { break }
            Start-Sleep -Milliseconds 200
        } while ([DateTime]::UtcNow -lt $deadline)
        if ($hit.Count -eq 0) { throw "No record found among $($records.Count) records." }
        if (-not $hit[0].ts -or -not $hit[0].cwd) { throw 'Record lacks ts or cwd.' }
        $secret = @($records | Where-Object { $_.command -like 'Write-Output password=*' })
        if ($secret.Count -eq 0) { throw 'Secret command was not audited.' }
        if ($secret[0].command -match 'hunter2secret' -or $secret[0].command -notmatch '\[REDACTED\]') { throw "Secret not masked: $($secret[0].command)" }
    }

    Check 'DELETE without Origin is refused, with Origin it ends the session' {
        $noOrigin = Invoke-WebRequest "http://127.0.0.1:$port/api/runs/sample-run/pty" -Method Delete -Headers @{ Authorization = "Bearer $token" } -SkipHttpErrorCheck
        if ($noOrigin.StatusCode -ne 403) { throw "Expected 403 without Origin, got $($noOrigin.StatusCode)." }
        $ok = Invoke-WebRequest "http://127.0.0.1:$port/api/runs/sample-run/pty" -Method Delete -Headers @{ Authorization = "Bearer $token"; Origin = $origin } -SkipHttpErrorCheck
        if ($ok.StatusCode -ne 200 -or -not (($ok.Content | ConvertFrom-Json).ended)) { throw "Expected ended=true, got $($ok.StatusCode) $($ok.Content)." }
        Read-Pty $fourth 10000
        if (-not $fourth.Closed) { throw 'Socket stayed open after DELETE.' }
    }
}
catch { Write-Host "FAIL test setup: $($_.Exception.Message)" -ForegroundColor Red; $failed++ }
finally {
    foreach ($client in $sockets) { Close-Pty $client }
    $leftover = @()
    if ($proc) {
        try { Update-SeenShells } catch { }
        if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue }
        $null = $proc.WaitForExit(5000)
        Start-Sleep -Milliseconds 1500
    }
    Check 'reader and every shell it started are gone' {
        if ($proc -and -not $proc.HasExited) { throw 'Reader still running.' }
        $script:leftover = @($seenShellPids | Where-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue })
        if ($script:leftover.Count -gt 0) { throw "Shells still alive after the reader stopped: $($script:leftover -join ', ')" }
    }
    foreach ($id in $leftover) { Stop-Process -Id $id -Force -ErrorAction SilentlyContinue }
    Remove-Item Env:AI_RUNS_DIR, Env:RUNS_DASHBOARD_TOKEN, Env:RUNS_DASHBOARD_PORT, Env:AI_SHELL_AUDIT_DIR -ErrorAction SilentlyContinue
    Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Host "Result: $passed passed, $failed failed"
if ($failed -gt 0) { exit 1 }
