# Stop API + Worker and the Docker infra. Data volumes are kept (never uses `down -v`).
# Usage: pwsh -File deploy/windows-server/stop.ps1 [-EnvFile .env.local]
param([string]$EnvFile = '.env.local')

$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
Set-Location $root
$dockerBin = 'C:\Program Files\Docker\Docker\resources\bin'
if (-not (Get-Command docker -ErrorAction SilentlyContinue)) { $env:Path += ";$dockerBin" }

$pidFile = Join-Path $env:TEMP 'hrm-run-local.pid'
if (Test-Path $pidFile) {
    $id = Get-Content $pidFile
    if ($id -and (Get-Process -Id $id -ErrorAction SilentlyContinue)) { taskkill /T /F /PID $id | Out-Null }
    $null = New-Item -ItemType File -Path $pidFile -Force   # reset marker
    Set-Content $pidFile ''
}
Get-Process -Name Hrm.Api, Hrm.Worker -ErrorAction SilentlyContinue | Stop-Process -Force

docker compose --env-file $EnvFile stop
Write-Host 'Stopped. Docker Desktop and data volumes are untouched.'
