# One-off migration of per-user machine state from the old name to the kit name:
#   %LOCALAPPDATA%\AITool  ->  %LOCALAPPDATA%\AiKit
# Run once per machine after pulling the AiKit rename. Safe to re-run (does nothing when the old folder is gone).
#   pwsh ai/tools/Migrate-AiKitState.ps1 -WhatIf   # preview
#   pwsh ai/tools/Migrate-AiKitState.ps1           # migrate
# What it does:
#   1. stops a running audit daemon (it listens on the old pipe name AITool-audit-<user>);
#   2. moves the folder (audit logs, wezterm session, caches); if AiKit already exists, copies only what is missing
#      and leaves the old folder for you to delete;
#   3. deletes the stale compiled clients (audit-client.exe, agent-state.exe) because the folder name is baked in.
# Afterwards rebuild them:
#   pwsh ai/hooks/audit-daemon/Install-AuditDaemon.ps1
#   pwsh ai/tools/wezterm/personal/Install-WezTermSetup.ps1   # only if you use the personal WezTerm setup
[CmdletBinding(SupportsShouldProcess)]
param()
$ErrorActionPreference = 'Stop'

$old = Join-Path $env:LOCALAPPDATA 'AITool'
$new = Join-Path $env:LOCALAPPDATA 'AiKit'

if (-not (Test-Path -LiteralPath $old)) { Write-Output "nothing to migrate: $old does not exist"; return }

$procs = @(Get-CimInstance Win32_Process -Filter "Name = 'powershell.exe'" | Where-Object { $_.CommandLine -like '*audit-daemon.ps1*' })
foreach ($p in $procs) {
    if ($PSCmdlet.ShouldProcess("PID $($p.ProcessId)", 'stop audit daemon')) { Stop-Process -Id $p.ProcessId -Force }
}

if (-not (Test-Path -LiteralPath $new)) {
    if ($PSCmdlet.ShouldProcess($old, "move to $new")) { Move-Item -LiteralPath $old -Destination $new }
} else {
    if ($PSCmdlet.ShouldProcess($old, "copy missing items into $new")) {
        Copy-Item -Path (Join-Path $old '*') -Destination $new -Recurse -Force:$false -ErrorAction SilentlyContinue
        Write-Output "copied missing items into $new; delete $old yourself once you have checked it"
    }
}

foreach ($exe in 'bin\audit-client.exe', 'bin\agent-state.exe') {
    $path = Join-Path $new $exe
    if ((Test-Path -LiteralPath $path) -and $PSCmdlet.ShouldProcess($path, 'delete stale client')) { Remove-Item -LiteralPath $path -Force }
}
Write-Output 'done. Rebuild the clients: pwsh ai/hooks/audit-daemon/Install-AuditDaemon.ps1'
