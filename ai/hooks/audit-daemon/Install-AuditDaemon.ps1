# Builds AuditClient.exe (needs only the .NET Framework compiler that ships with Windows) into
# %LOCALAPPDATA%\AiKit\bin and, with -Stop, stops a running audit daemon. The hook in .claude/settings.json uses the
# client when it exists and the plain PowerShell hook otherwise, so installing is optional and reversible
# (delete the exe or run with -Uninstall).
#   pwsh ai/hooks/audit-daemon/Install-AuditDaemon.ps1            # build / rebuild
#   pwsh ai/hooks/audit-daemon/Install-AuditDaemon.ps1 -Stop      # stop the daemon (it restarts on the next hook call)
#   pwsh ai/hooks/audit-daemon/Install-AuditDaemon.ps1 -Uninstall # stop the daemon and delete the exe
param([switch]$Stop, [switch]$Uninstall)
$ErrorActionPreference = 'Stop'

$binDir = Join-Path $env:LOCALAPPDATA 'AiKit\bin'
$exe = Join-Path $binDir 'audit-client.exe'

if ($Stop -or $Uninstall) {
    $procs = @(Get-CimInstance Win32_Process -Filter "Name = 'powershell.exe'" | Where-Object { $_.CommandLine -like '*audit-daemon.ps1*' })
    foreach ($p in $procs) { Stop-Process -Id $p.ProcessId -Force }
    Write-Output "stopped $($procs.Count) daemon process(es)"
    if ($Uninstall -and (Test-Path -LiteralPath $exe)) { Remove-Item -LiteralPath $exe -Force; Write-Output "removed $exe" }
    return
}

$csc = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw "csc.exe not found at $csc" }
New-Item -ItemType Directory -Force -Path $binDir | Out-Null
& $csc /nologo /optimize /target:exe "/out:$exe" (Join-Path $PSScriptRoot 'AuditClient.cs')
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $exe)) { throw "compile failed (csc exit $LASTEXITCODE)" }
Write-Output "built $exe"
