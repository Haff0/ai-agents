# Start the hybrid local stack on a Windows server: Docker infra + API + Worker (background).
# Usage: pwsh -File deploy/windows-server/start.ps1 [-Migrate] [-EnvFile .env.local]
param(
    [string]$EnvFile = '.env.local',
    [switch]$Migrate
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
Set-Location $root
$dockerBin = 'C:\Program Files\Docker\Docker\resources\bin'
if (-not (Get-Command docker -ErrorAction SilentlyContinue)) { $env:Path += ";$dockerBin" }
if (-not (Test-Path $EnvFile)) { throw "$EnvFile not found. See deploy/windows-server/README.md section 1." }

# 1. Docker engine
docker info *> $null
if ($LASTEXITCODE -ne 0) {
    Write-Host 'Starting Docker Desktop...'
    Start-Process 'C:\Program Files\Docker\Docker\Docker Desktop.exe'
    $deadline = (Get-Date).AddMinutes(3)
    do { Start-Sleep 5; docker info *> $null } while ($LASTEXITCODE -ne 0 -and (Get-Date) -lt $deadline)
    if ($LASTEXITCODE -ne 0) { throw 'Docker engine did not become ready in 3 minutes.' }
}

# 2. Infra
docker compose --env-file $EnvFile up -d postgres redis rabbitmq
if ($LASTEXITCODE -ne 0) { throw 'docker compose up failed.' }

# 3. Migration (optional)
if ($Migrate) { pwsh -NoProfile -File scripts/run-local.ps1 -EnvFile $EnvFile -Migrate }

# 4. API + Worker in background
$pidFile = Join-Path $env:TEMP 'hrm-run-local.pid'
$log = Join-Path $env:TEMP 'hrm-run-local.log'
if (Test-Path $pidFile) {
    $old = Get-Content $pidFile
    if ($old -and (Get-Process -Id $old -ErrorAction SilentlyContinue)) { throw "Already running (PID $old). Run stop.ps1 first." }
}
$p = Start-Process pwsh -ArgumentList '-NoProfile', '-File', 'scripts/run-local.ps1', '-EnvFile', $EnvFile `
    -WindowStyle Hidden -PassThru -RedirectStandardOutput $log -RedirectStandardError "$log.err"
Set-Content $pidFile $p.Id
Write-Host "Launcher PID $($p.Id); log $log"

# 5. Wait for health
$deadline = (Get-Date).AddMinutes(3)
$api = $false; $worker = $false
while ((Get-Date) -lt $deadline -and -not ($api -and $worker)) {
    Start-Sleep 5
    try { Invoke-WebRequest http://localhost:8080/health/ready -UseBasicParsing -TimeoutSec 3 | Out-Null; $api = $true } catch {
        # /health/ready returns 503 when Degraded (expected locally): any HTTP response means the API is up.
        if ($_.Exception.Response) { $api = $true }
    }
    try { Invoke-WebRequest http://localhost:9465/health -UseBasicParsing -TimeoutSec 3 | Out-Null; $worker = $true } catch {
        if ($_.Exception.Response) { $worker = $true }
    }
}
Write-Host "API 8080: $api | Worker 9465: $worker"
if (-not ($api -and $worker)) { Write-Warning "Not healthy yet. See $log and $log.err"; exit 1 }
