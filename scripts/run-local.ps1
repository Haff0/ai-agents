param(
    [string]$EnvFile = (Join-Path $PSScriptRoot '..\.env.local'),
    [switch]$Migrate
)

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')

# Nạp KEY=VALUE vào môi trường của tiến trình này (con kế thừa)
Get-Content $EnvFile | ForEach-Object {
    $line = $_.Trim()
    if ($line -eq '' -or $line.StartsWith('#')) { return }
    $i = $line.IndexOf('=')
    if ($i -lt 1) { return }
    [Environment]::SetEnvironmentVariable($line.Substring(0, $i).Trim(), $line.Substring($i + 1).Trim(), 'Process')
}

Set-Location $root

if ($Migrate) {
    dotnet tool restore
    dotnet ef database update --project src/Hrm.Infrastructure
    return
}

# Build tuần tự trước để hai tiến trình không tranh nhau ghi obj/
dotnet build src/Hrm.Api    --nologo -v q
dotnet build src/Hrm.Worker --nologo -v q

$procs = @()
try {
    $procs += Start-Process dotnet -ArgumentList 'run', '--project', 'src/Hrm.Api',    '--no-build', '--no-launch-profile' -NoNewWindow -PassThru
    $procs += Start-Process dotnet -ArgumentList 'run', '--project', 'src/Hrm.Worker', '--no-build', '--no-launch-profile' -NoNewWindow -PassThru
    Wait-Process -Id ($procs | ForEach-Object Id)
}
finally {
    # Ctrl+C: tắt cả cây tiến trình, tránh app con bị mồ côi
    $procs | ForEach-Object { if (-not $_.HasExited) { taskkill /T /F /PID $_.Id | Out-Null } }
}
