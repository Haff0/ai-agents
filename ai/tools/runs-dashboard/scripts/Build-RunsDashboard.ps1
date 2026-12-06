<#
.SYNOPSIS
  Builds the runs dashboard: the web app (web/dist) and the reader (server/bin/Release).
.DESCRIPTION
  Web: runs `npm ci` only when node_modules is missing or package-lock.json is newer than the install, then
  `npm run build` in web/. Reader: `dotnet build -c Release` of server/RunsReader.csproj.
  Needs Node.js with npm (web) and the .NET 10 SDK (reader); each is checked first with a clear message.
.EXAMPLE
  pwsh -NoProfile -File ai/tools/runs-dashboard/scripts/Build-RunsDashboard.ps1
.EXAMPLE
  pwsh -NoProfile -File ai/tools/runs-dashboard/scripts/Build-RunsDashboard.ps1 -SkipWeb
#>
[CmdletBinding()]
param(
    [switch]$SkipWeb,
    [switch]$SkipServer
)
$ErrorActionPreference = 'Stop'

$toolRoot = Split-Path -Parent $PSScriptRoot
$webDir = Join-Path $toolRoot 'web'
$serverProject = Join-Path $toolRoot 'server\RunsReader.csproj'

function Invoke-Native {
    param([string]$Label, [scriptblock]$Command)
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "$Label failed (exit code $LASTEXITCODE)." }
}

function Build-Web {
    if (-not (Get-Command npm -ErrorAction SilentlyContinue) -or -not (Get-Command node -ErrorAction SilentlyContinue)) {
        throw 'Node.js with npm was not found on PATH. Install Node.js (LTS), open a new terminal and run this script again, or pass -SkipWeb to build only the reader.'
    }
    $modules = Join-Path $webDir 'node_modules'
    $installMarker = Join-Path $modules '.package-lock.json'   # written by npm after every install
    $lockFile = Join-Path $webDir 'package-lock.json'
    $needInstall = -not (Test-Path -LiteralPath $installMarker -PathType Leaf)
    if (-not $needInstall -and (Test-Path -LiteralPath $lockFile -PathType Leaf)) {
        $needInstall = (Get-Item -LiteralPath $lockFile).LastWriteTimeUtc -gt (Get-Item -LiteralPath $installMarker).LastWriteTimeUtc
    }
    Push-Location $webDir
    try {
        if ($needInstall) {
            Write-Host 'web: npm ci'
            Invoke-Native 'npm ci' { npm ci --no-audit --no-fund }
        }
        else { Write-Host 'web: node_modules is up to date, skipping npm ci' }
        Write-Host 'web: npm run build'
        Invoke-Native 'npm run build' { npm run build }
    }
    finally { Pop-Location }
}

function Build-Server {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw 'The .NET SDK was not found on PATH. Install the .NET 10 SDK, open a new terminal and run this script again, or pass -SkipServer to build only the web app.'
    }
    $sdk = ((& dotnet --version 2>$null) | Select-Object -First 1)
    $major = 0
    if (-not $sdk -or -not [int]::TryParse(($sdk -split '\.')[0], [ref]$major) -or $major -lt 10) {
        throw "The reader targets net10.0 and needs the .NET 10 SDK or newer (found: $sdk)."
    }
    Write-Host 'server: dotnet build -c Release'
    Invoke-Native 'dotnet build' { dotnet build $serverProject -c Release --nologo -v quiet }
}

try {
    if ($SkipWeb -and $SkipServer) { throw 'Nothing to build: both -SkipWeb and -SkipServer were given.' }
    if (-not $SkipWeb) { Build-Web }
    if (-not $SkipServer) { Build-Server }
    Write-Host 'Runs dashboard build finished.'
}
catch {
    [Console]::Error.WriteLine("Build-RunsDashboard failed: $($_.Exception.Message)")
    exit 1
}
