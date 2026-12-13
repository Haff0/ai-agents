# Tests of the resident guard daemon (ai/hooks/guard-daemon): guard-client.exe must give the same verdict, stdout and
# stderr as running ai/hooks/pre-tool-hook.ps1 directly, forward AI_* variables per call, survive a stopped daemon and
# fail closed when the guards cannot be found. Needs guard-client.exe (built here when missing). Logs go to a temp dir.
# Run: pwsh -NoProfile -File ai/tools/tests/Test-GuardDaemon.ps1
$ErrorActionPreference = 'Stop'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
$installer = Join-Path $root 'ai\hooks\guard-daemon\Install-GuardDaemon.ps1'
$exe = Join-Path $env:LOCALAPPDATA 'AiKit\bin\guard-client.exe'
if (-not (Test-Path -LiteralPath $exe)) { & $installer | Out-Null }
$dispatcher = Join-Path $root 'ai\hooks\pre-tool-hook.ps1'

$temp = Join-Path ([IO.Path]::GetTempPath()) "guard-daemon-test-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Force -Path "$temp\audit", "$temp\runs", "$temp\empty" | Out-Null
$env:AI_SHELL_AUDIT_DIR = "$temp\audit"
$env:AI_RUNS_DIR = "$temp\runs"
$env:CLAUDE_PROJECT_DIR = $root
$project = Get-Content -Raw -LiteralPath (Join-Path $root 'ai\project.json') | ConvertFrom-Json

$script:passed = 0
$script:failed = 0
function Assert-That {
    param([bool]$Condition, [string]$Name, [string]$Detail = '')
    if ($Condition) { $script:passed++; return }
    $script:failed++
    Write-Host "FAIL: $Name $Detail"
}

function New-Payload {
    param([string]$Tool, [hashtable]$ToolInput)
    return @{ session_id = 'sid'; cwd = $root; tool_name = $Tool; tool_input = $ToolInput } | ConvertTo-Json -Compress -Depth 5
}

# Runs a command with a payload on stdin; returns @{ Code; Out; Err }. Stdout and stderr go through temp files.
function Invoke-WithPayload {
    param([string]$File, [string[]]$Arguments, [string]$Payload, [hashtable]$Env = @{})
    $psi = New-Object Diagnostics.ProcessStartInfo
    $psi.FileName = $File
    $psi.Arguments = ($Arguments -join ' ')
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    foreach ($key in $Env.Keys) { $psi.EnvironmentVariables[$key] = $Env[$key] }
    $p = [Diagnostics.Process]::Start($psi)
    $err = $p.StandardError.ReadToEndAsync()
    $bytes = (New-Object Text.UTF8Encoding($false)).GetBytes($Payload)
    $p.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length)
    $p.StandardInput.Close()
    $out = $p.StandardOutput.ReadToEnd()
    $p.WaitForExit()
    return @{ Code = $p.ExitCode; Out = $out.Trim(); Err = $err.Result.Trim() }
}

# JSON answers are compared by content: the order of their properties is not fixed.
function ConvertTo-SortedValue {
    param($Value)
    if ($Value -isnot [pscustomobject]) { return $Value }
    $sorted = [ordered]@{}
    foreach ($name in ($Value.PSObject.Properties.Name | Sort-Object)) { $sorted[$name] = ConvertTo-SortedValue $Value.$name }
    return $sorted
}

function ConvertTo-Canonical {
    param([string]$Text)
    try { return (ConvertTo-SortedValue ($Text | ConvertFrom-Json)) | ConvertTo-Json -Compress -Depth 10 }
    catch { return $Text }
}

function Invoke-Direct { param([string]$Payload) Invoke-WithPayload (Get-Command pwsh).Source @('-NoProfile', '-File', "`"$dispatcher`"") $Payload }
function Invoke-Client { param([string]$Payload, [hashtable]$Env = @{}) Invoke-WithPayload $exe @() $Payload $Env }

try {
    & $installer -Stop | Out-Null

    # --- same answer as the script, for allowed, blocked and "ask" calls ---
    $git = 'git status'
    $cases = [ordered]@{
        'shell allowed'         = New-Payload 'PowerShell' @{ command = 'Get-Date' }
        'bash allowed'          = New-Payload 'Bash' @{ command = 'ls' }
        'direct git'            = New-Payload 'PowerShell' @{ command = $git }
        'direct build'          = New-Payload 'PowerShell' @{ command = "dotnet build $($project.paths.reposDir)/$($project.repos[0])" }
        'glob outside root'     = New-Payload 'Glob' @{ pattern = '*.md'; path = 'C:\Windows' }
        'edit guard file (ask)' = New-Payload 'Edit' @{ file_path = "$root/ai/hooks/pre-tool-hook.ps1"; old_string = 'a'; new_string = 'b' }
        'edit normal file'      = New-Payload 'Write' @{ file_path = "$root/$($project.paths.docsDir)/x.md"; content = 'x' }
        'malformed payload'     = 'not json'
        'empty payload'         = ''
    }
    foreach ($name in $cases.Keys) {
        $direct = Invoke-Direct $cases[$name]
        $viaClient = Invoke-Client $cases[$name]
        Assert-That ($direct.Code -eq $viaClient.Code) "$name : exit code" "direct=$($direct.Code) client=$($viaClient.Code) err=$($viaClient.Err)"
        Assert-That ((ConvertTo-Canonical $direct.Out) -eq (ConvertTo-Canonical $viaClient.Out)) "$name : stdout" "direct=[$($direct.Out)] client=[$($viaClient.Out)]"
        Assert-That ($direct.Err -eq $viaClient.Err) "$name : stderr" "direct=[$($direct.Err)] client=[$($viaClient.Err)]"
    }
    Assert-That ((Invoke-Client $cases['direct git']).Code -eq 2) 'direct git is blocked through the daemon'
    Assert-That ((Invoke-Client $cases['shell allowed']).Code -eq 0) 'allowed call passes through the daemon'

    # --- AI_* variables belong to one call: forwarded, and not kept for the next call ---
    $envPayload = New-Payload 'Bash' @{ command = 'ls' }
    $null = Invoke-Client $envPayload @{ AI_TASK_RUN_ID = 'daemon-test-run' }
    $runLog = Join-Path $temp 'runs\daemon-test-run\activity.jsonl'
    Assert-That (Test-Path -LiteralPath $runLog) 'AI_TASK_RUN_ID reaches the daemon'
    $lines = if (Test-Path -LiteralPath $runLog) { @(Get-Content -LiteralPath $runLog).Count } else { 0 }
    $null = Invoke-Client $envPayload
    $after = if (Test-Path -LiteralPath $runLog) { @(Get-Content -LiteralPath $runLog).Count } else { 0 }
    Assert-That ($lines -eq $after) 'AI_TASK_RUN_ID does not leak into the next call' "before=$lines after=$after"

    # --- several calls at once all get their own right answer ---
    $jobs = 1..8 | ForEach-Object {
        $blocked = $_ % 2 -eq 0
        $payload = if ($blocked) { $cases['direct git'] } else { $cases['shell allowed'] }
        [pscustomobject]@{ Blocked = $blocked; Job = (Start-ThreadJob { param($file, $text, $dir, $audit, $runs)
                    $psi = New-Object Diagnostics.ProcessStartInfo $file
                    $psi.UseShellExecute = $false; $psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
                    $psi.EnvironmentVariables['CLAUDE_PROJECT_DIR'] = $dir
                    $psi.EnvironmentVariables['AI_SHELL_AUDIT_DIR'] = $audit
                    $psi.EnvironmentVariables['AI_RUNS_DIR'] = $runs
                    $p = [Diagnostics.Process]::Start($psi)
                    $bytes = (New-Object Text.UTF8Encoding($false)).GetBytes($text)
                    $p.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length); $p.StandardInput.Close()
                    $null = $p.StandardOutput.ReadToEnd(); $null = $p.StandardError.ReadToEnd(); $p.WaitForExit()
                    $p.ExitCode } -ArgumentList $exe, $payload, $root, "$temp\audit", "$temp\runs")
        }
    }
    foreach ($j in $jobs) {
        $code = Receive-Job $j.Job -Wait -AutoRemoveJob
        Assert-That ($code -eq $(if ($j.Blocked) { 2 } else { 0 })) 'parallel call verdict' "blocked=$($j.Blocked) code=$code"
    }

    # --- a stopped daemon is started again; the slow path gives the same verdict ---
    & $installer -Stop | Out-Null
    Assert-That ((Invoke-Client $cases['direct git']).Code -eq 2) 'cold start after the daemon was stopped'
    Assert-That ((Invoke-Client $cases['direct git'] @{ AI_GUARD_DAEMON = '0' }).Code -eq 2) 'AI_GUARD_DAEMON=0 uses the slow path and still blocks'
    Assert-That ((Invoke-Client $cases['shell allowed'] @{ AI_GUARD_DAEMON = '0' }).Code -eq 0) 'AI_GUARD_DAEMON=0 lets an allowed call through'

    # --- no guards under the project dir: the call is blocked ---
    $noGuards = Invoke-Client $cases['shell allowed'] @{ CLAUDE_PROJECT_DIR = "$temp\empty" }
    Assert-That ($noGuards.Code -eq 2) 'missing guards block the call' "code=$($noGuards.Code)"
    Assert-That ($noGuards.Err -match 'not found') 'missing guards say why' $noGuards.Err

    # --- a dispatcher that cannot load blocks the call (pwsh -File would only exit 1, which does not block) ---
    $broken = Join-Path $temp 'broken'
    New-Item -ItemType Directory -Force -Path "$broken\ai\hooks" | Out-Null
    Set-Content -LiteralPath "$broken\ai\hooks\pre-tool-hook.ps1" -Value 'function Broken {'
    $brokenResult = Invoke-Client $cases['shell allowed'] @{ CLAUDE_PROJECT_DIR = $broken }
    Assert-That ($brokenResult.Code -eq 2) 'a broken dispatcher blocks the call' "code=$($brokenResult.Code) err=$($brokenResult.Err)"

    # --- speed: warm daemon against a fresh PowerShell per call ---
    $null = Invoke-Client $cases['shell allowed']
    $warm = 1..8 | ForEach-Object { (Measure-Command { $null = Invoke-Client $cases['shell allowed'] }).TotalMilliseconds }
    $slow = 1..3 | ForEach-Object { (Measure-Command { $null = Invoke-Direct $cases['shell allowed'] }).TotalMilliseconds }
    $warmMedian = [int](($warm | Sort-Object)[[int]($warm.Count / 2)])
    $slowMedian = [int](($slow | Sort-Object)[[int]($slow.Count / 2)])
    Write-Host "speed: daemon median $warmMedian ms, fresh PowerShell median $slowMedian ms"
    Assert-That ($warmMedian -lt $slowMedian) 'the daemon is faster than a fresh PowerShell' "daemon=$warmMedian fresh=$slowMedian"
}
finally {
    & $installer -Stop | Out-Null
    Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "guard daemon tests: $script:passed passed, $script:failed failed"
if ($script:failed -gt 0) { exit 1 }
