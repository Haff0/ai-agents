<#
.SYNOPSIS
  Opens the runs dashboard. Thin wrapper of ai/tools/runs-dashboard/scripts/Start-RunsDashboard.ps1.
.DESCRIPTION
  Kept for people who type this name. Forwards -Port and -NoOpen. The default port is now the runs
  dashboard reader's (8766); the AgentGateway no longer serves a dashboard.
.EXAMPLE
  pwsh -NoProfile -File ai/tools/Open-RunsDashboard.ps1
#>
[CmdletBinding()]
param(
    [int]$Port = 8766,
    [switch]$NoOpen
)
$ErrorActionPreference = 'Stop'

$start = Join-Path $PSScriptRoot 'runs-dashboard\scripts\Start-RunsDashboard.ps1'
& $start -Port $Port -NoOpen:$NoOpen
exit $LASTEXITCODE
