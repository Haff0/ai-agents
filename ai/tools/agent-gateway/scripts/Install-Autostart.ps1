# Registers (or removes) a per-user scheduled task that starts `agent-gateway serve` at logon.
#   .\scripts\Install-Autostart.ps1            install and start now
#   .\scripts\Install-Autostart.ps1 -Remove    stop and remove
# No administrator rights needed: the task runs as the current user, hidden, on 127.0.0.1 only.
[CmdletBinding()]
param([switch]$Remove, [int]$Port = 8765)
$ErrorActionPreference = 'Stop'
$name = 'AgentGateway'
$launcher = Join-Path $PSScriptRoot 'agent-gateway.ps1'

if ($Remove) {
    Stop-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $name -Confirm:$false -ErrorAction SilentlyContinue
    Write-Host "Removed task $name."
    return
}

$pwsh = (Get-Command pwsh).Source
$action = New-ScheduledTaskAction -Execute $pwsh -Argument "-NoProfile -WindowStyle Hidden -File `"$launcher`" serve --port $Port"
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) -MultipleInstances IgnoreNew
Register-ScheduledTask -TaskName $name -Action $action -Trigger $trigger -Settings $settings `
    -Description 'agent-gateway: HTTP gateway for AI agents on 127.0.0.1' -Force | Out-Null
Start-ScheduledTask -TaskName $name
Write-Host "Task $name installed and started on http://127.0.0.1:$Port/"
Write-Host "Token file: $env:LOCALAPPDATA\AgentGateway\token.txt (created on first start)"
