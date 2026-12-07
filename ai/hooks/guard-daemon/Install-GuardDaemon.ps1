# Builds guard-client.exe (needs only the .NET Framework compiler that ships with Windows) into %LOCALAPPDATA%\AiKit\bin,
# and stops the resident guard daemons. Nothing runs until the PreToolUse hook command calls the client, so building is
# optional and reversible (delete the exe or run with -Uninstall).
#   pwsh ai/hooks/guard-daemon/Install-GuardDaemon.ps1            # build / rebuild (stops running daemons first)
#   pwsh ai/hooks/guard-daemon/Install-GuardDaemon.ps1 -Stop      # stop the daemons (they restart on the next hook call)
#   pwsh ai/hooks/guard-daemon/Install-GuardDaemon.ps1 -Uninstall # stop the daemons and delete the exe
# Run it again after GuardClient.cs changes. A daemon picks up edits of guards and policies by itself.
param([switch]$Stop, [switch]$Uninstall)
$ErrorActionPreference = 'Stop'

$binDir = Join-Path $env:LOCALAPPDATA 'AiKit\bin'
$exe = Join-Path $binDir 'guard-client.exe'

function Stop-GuardDaemon {
    $procs = @(Get-CimInstance Win32_Process | Where-Object { $_.Name -match '^(pwsh|powershell)\.exe$' -and $_.CommandLine -like '*guard-daemon.ps1*' })
    foreach ($p in $procs) { Stop-Process -Id $p.ProcessId -Force }
    # A start-up failure marker makes clients skip the daemon for 10 minutes.
    Remove-Item -Path (Join-Path $env:LOCALAPPDATA 'AiKit\guard-daemon-*.failed') -Force -ErrorAction SilentlyContinue
    Write-Output "stopped $($procs.Count) daemon process(es)"
}

if ($Stop -or $Uninstall) {
    Stop-GuardDaemon
    if ($Uninstall -and (Test-Path -LiteralPath $exe)) { Remove-Item -LiteralPath $exe -Force; Write-Output "removed $exe" }
    return
}

# PowerShell 7 has no csc.exe next to its runtime: use the .NET Framework compiler of Windows (C# 5).
$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { $csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path -LiteralPath $csc)) { throw 'csc.exe of the .NET Framework 4 was not found.' }
Stop-GuardDaemon
New-Item -ItemType Directory -Force -Path $binDir | Out-Null
& $csc /nologo /optimize /target:exe "/out:$exe" (Join-Path $PSScriptRoot 'GuardClient.cs')
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $exe)) { throw "compile failed (csc exit $LASTEXITCODE)" }
Write-Output "built $exe"
