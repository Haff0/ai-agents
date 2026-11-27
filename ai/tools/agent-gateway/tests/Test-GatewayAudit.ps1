# Tests the audit records written by Invoke-Gateway.ps1 using a local HTTP stub.
$ErrorActionPreference = 'Stop'
$gateway = Join-Path $PSScriptRoot '..\scripts\Invoke-Gateway.ps1'
$dir = Join-Path ([IO.Path]::GetTempPath()) ('gateway-audit-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$script:failures = 0
function Check([string]$Name, [bool]$Ok, $Detail = '') {
    if ($Ok) { Write-Host "PASS  $Name" }
    else { Write-Host "FAIL  $Name  $Detail"; $script:failures++ }
}
function Get-FreePort {
    for ($i = 0; $i -lt 200; $i++) {
        $port = Get-Random -Minimum 18700 -Maximum 19000
        $probe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, $port)
        try { $probe.Start(); return $port }
        catch { }
        finally { $probe.Stop() }
    }
    throw 'Could not find a free port in the requested range.'
}
function Start-Stub([int]$Port) {
    $listener = [Net.HttpListener]::new()
    $listener.Prefixes.Add("http://127.0.0.1:$Port/")
    $listener.Start()
    $runspace = [RunspaceFactory]::CreateRunspace()
    $runspace.Open()
    $ps = [PowerShell]::Create()
    $ps.Runspace = $runspace
    [void]$ps.AddScript({
        param($Server)
        $run = '{"ok":true,"combo":"codex-pool","attempts":[{"connection":"codex","outcome":"failed","detail":"QuotaExhausted (HTTP 429)","milliseconds":10},{"connection":"codex-work","outcome":"ok","milliseconds":20}],"usage":{"inputTokens":5,"outputTokens":7}}'
        $blocked = '{"ok":false,"combo":"codex-pool","policyBlocked":true,"attempts":[{"connection":"-","outcome":"skipped","detail":"too long","milliseconds":0}]}'
        $fanout = '{"ok":true,"results":[{"id":"a","result":{"ok":true,"combo":"codex-pool","attempts":[{"connection":"codex","outcome":"ok","milliseconds":5}]}},{"id":"b","result":{"ok":true,"combo":"codex-pool","attempts":[{"connection":"codex-agent","outcome":"ok","milliseconds":6}]}}]}'
        while ($Server.IsListening) {
            try { $context = $Server.GetContext() } catch { break }
            $path = $context.Request.Url.AbsolutePath
            $reader = [IO.StreamReader]::new($context.Request.InputStream, $context.Request.ContentEncoding)
            $requestBody = $reader.ReadToEnd()
            $reader.Dispose()
            if ($path -eq '/status') { $status = 200; $content = '{"ok":true}' }
            elseif ($path -eq '/fanout') { $status = 200; $content = $fanout }
            elseif ($requestBody -match 'blocked SECRET-MARK-12345') { $status = 403; $content = $blocked }
            else { $status = 200; $content = $run }
            $bytes = [Text.Encoding]::UTF8.GetBytes($content)
            $context.Response.StatusCode = $status
            $context.Response.ContentType = 'application/json'
            $context.Response.ContentLength64 = $bytes.Length
            $context.Response.OutputStream.Write($bytes, 0, $bytes.Length)
            $context.Response.Close()
        }
    }).AddArgument($listener)
    $handle = $ps.BeginInvoke()
    return @{ Listener = $listener; Runspace = $runspace; PowerShell = $ps; Handle = $handle }
}
function Invoke-Case([int]$Port, [string]$Path, [string]$Body, [string]$AuditDir, [switch]$Blocked) {
    New-Item -ItemType Directory -Force -Path $AuditDir | Out-Null
    $env:AGENT_GATEWAY_TOKEN = 'test-token'
    $env:AI_SHELL_AUDIT_DIR = $AuditDir
    $env:AI_CALLER = 'test-ai'
    $env:AI_CALL_DEPTH = '0'
    $args = @('-NoProfile', '-File', $gateway, '-Path', $Path, '-Port', $Port)
    if ($null -ne $Body) { $args += @('-Body', $Body) }
    $start = [Diagnostics.ProcessStartInfo]::new('pwsh')
    $start.UseShellExecute = $false
    foreach ($arg in $args) { [void]$start.ArgumentList.Add([string]$arg) }
    $process = [Diagnostics.Process]::Start($start)
    $process.WaitForExit()
    return $process.ExitCode
}
function Read-Records([string]$AuditDir) {
    $records = @()
    foreach ($file in @(Get-ChildItem -LiteralPath $AuditDir -Filter '*.jsonl' -File)) {
        foreach ($line in Get-Content -LiteralPath $file.FullName) { $records += $line | ConvertFrom-Json }
    }
    return ,$records
}
$stub = $null
try {
    $port = Get-FreePort
    $stub = Start-Stub $port

    $prompt = 'run SECRET-MARK-12345 once'
    $body = @{ combo = 'codex-pool'; prompt = $prompt; sensitivity = 'internal' } | ConvertTo-Json -Compress
    Check 'run returns success' ((Invoke-Case $port '/run' $body (Join-Path $dir 'run')) -eq 0)
    $records = Read-Records (Join-Path $dir 'run')
    Check 'run writes two cross-ai-call gateway records' ($records.Count -eq 2 -and @($records | Where-Object { $_.type -eq 'cross-ai-call' -and $_.via -eq 'gateway' }).Count -eq 2)
    $failed = @($records | Where-Object target -eq 'codex')[0]
    $succeeded = @($records | Where-Object target -eq 'codex-work')[0]
    Check 'failed provider attempt is recorded' ($failed.launched -and -not $failed.ok -and $failed.error -eq 'QuotaExhausted (HTTP 429)')
    Check 'successful provider has combined usage' ($succeeded.launched -and $succeeded.ok -and $succeeded.usage.totalTokens -eq 12)
    $runText = (Get-ChildItem -LiteralPath (Join-Path $dir 'run') -Filter '*.jsonl' -File | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw }) -join "`n"
    Check 'run prompt length and secrecy' ($records.Count -eq 2 -and @($records | Where-Object promptChars -ne $prompt.Length).Count -eq 0 -and $runText -notmatch 'SECRET-MARK-12345')

    $blockedDir = Join-Path $dir 'blocked'
    $blockedBody = @{ combo = 'codex-pool'; prompt = 'blocked SECRET-MARK-12345'; sensitivity = 'internal' } | ConvertTo-Json -Compress
    Check 'blocked request returns HTTP failure' ((Invoke-Case $port '/run' $blockedBody $blockedDir) -eq 1)
    $records = Read-Records $blockedDir
    Check 'policy block writes one non-launched record' ($records.Count -eq 1 -and $records[0].target -eq 'gateway:codex-pool' -and -not $records[0].launched -and -not $records[0].ok -and $records[0].error -eq 'policy-blocked')

    $jobs = @(@{ id = 'a'; combo = 'codex-pool'; prompt = 'A SECRET-MARK-12345' }, @{ id = 'b'; combo = 'codex-pool'; prompt = 'job b has a longer prompt SECRET-MARK-12345' })
    $fanoutBody = @{ jobs = $jobs } | ConvertTo-Json -Depth 5 -Compress
    Check 'fanout returns success' ((Invoke-Case $port '/fanout' $fanoutBody (Join-Path $dir 'fanout')) -eq 0)
    $records = Read-Records (Join-Path $dir 'fanout')
    $a = @($records | Where-Object target -eq 'codex')[0]
    $b = @($records | Where-Object target -eq 'codex-agent')[0]
    Check 'fanout records both successful providers' ($records.Count -eq 2 -and $a.launched -and $a.ok -and $b.launched -and $b.ok)
    Check 'fanout prompt lengths are per job' ($a.promptChars -eq $jobs[0].prompt.Length -and $b.promptChars -eq $jobs[1].prompt.Length)

    $downPort = Get-FreePort
    $downBody = @{ combo = 'codex-pool'; prompt = 'offline SECRET-MARK-12345' } | ConvertTo-Json -Compress
    Check 'unreachable gateway exits with failure' ((Invoke-Case $downPort '/run' $downBody (Join-Path $dir 'down')) -eq 1)
    $records = Read-Records (Join-Path $dir 'down')
    Check 'unreachable call writes one failure record' ($records.Count -eq 1 -and -not $records[0].launched -and -not $records[0].ok -and $records[0].error -eq 'unreachable')

    Check 'status GET succeeds without an audit record' ((Invoke-Case $port '/status' $null (Join-Path $dir 'status')) -eq 0 -and (Read-Records (Join-Path $dir 'status')).Count -eq 0)
    $auditText = (Get-ChildItem -LiteralPath $dir -Filter '*.jsonl' -File -Recurse | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw }) -join "`n"
    Check 'no audit file contains prompt text' ($auditText -notmatch 'SECRET-MARK-12345')
}
finally {
    if ($stub) {
        $stub.Listener.Stop()
        $stub.PowerShell.Stop()
        $stub.PowerShell.Dispose()
        $stub.Runspace.Dispose()
    }
    Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
    'AGENT_GATEWAY_TOKEN', 'AI_SHELL_AUDIT_DIR', 'AI_CALLER', 'AI_CALL_DEPTH' | ForEach-Object { Remove-Item "Env:\$_" -ErrorAction SilentlyContinue }
}
if ($script:failures -gt 0) { Write-Host "$script:failures check(s) FAILED"; exit 1 }
Write-Host 'All checks passed'
