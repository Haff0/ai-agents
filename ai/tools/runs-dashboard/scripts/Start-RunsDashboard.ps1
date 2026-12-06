<#
.SYNOPSIS
  Starts the runs dashboard reader in the background and opens it in the default browser.
.DESCRIPTION
  Builds first (Build-RunsDashboard.ps1) when the reader DLL or web/dist is missing or older than its sources.
  Starts the reader hidden on 127.0.0.1:<Port> unless /api/health already answers, waits up to 15 s for it, then
  opens http://127.0.0.1:<Port>/#token=<token>. The token comes from RUNS_DASHBOARD_TOKEN or, if unset, from
  <parent of the runs root>/runs-dashboard/token.txt (the same place the reader uses). It travels only in the URL
  fragment, which the browser never sends over HTTP, and is never printed by this script.
  The process id of a reader started here is kept next to the token (reader-<port>.pid) so -Stop can end it.
  The runs root is AI_RUNS_DIR, or %LOCALAPPDATA%\AiKit\runs when that is not set.
.PARAMETER Port
  Port on 127.0.0.1 (default 8766).
.PARAMETER NoOpen
  Do not open a browser; print the URL without the token.
.PARAMETER Stop
  Stop the reader that this script started on <Port> (and its shell child processes), then exit.
.EXAMPLE
  pwsh -NoProfile -File ai/tools/runs-dashboard/scripts/Start-RunsDashboard.ps1
.EXAMPLE
  pwsh -NoProfile -File ai/tools/runs-dashboard/scripts/Start-RunsDashboard.ps1 -Stop
#>
[CmdletBinding()]
param(
    [ValidateRange(1, 65535)][int]$Port = 8766,
    [switch]$NoOpen,
    [switch]$Stop
)
$ErrorActionPreference = 'Stop'

$toolRoot = Split-Path -Parent $PSScriptRoot
$kitRoot = [IO.Path]::GetFullPath((Join-Path $toolRoot '..\..\..'))
$serverDir = Join-Path $toolRoot 'server'
$webDir = Join-Path $toolRoot 'web'
$readerDll = Join-Path $serverDir 'bin\Release\net10.0\RunsReader.dll'
$webIndex = Join-Path $webDir 'dist\index.html'
$buildScript = Join-Path $PSScriptRoot 'Build-RunsDashboard.ps1'

. (Join-Path $kitRoot 'ai\tools\lib\RunState.ps1')   # Get-AiRunsRoot: same rule the writers use

# Same derivation as ReaderOptions.cs in the reader.
$runsRoot = [IO.Path]::GetFullPath((Get-AiRunsRoot))
$parent = [IO.Directory]::GetParent($runsRoot)
$stateDir = Join-Path $(if ($parent) { $parent.FullName } else { $runsRoot }) 'runs-dashboard'
$tokenPath = Join-Path $stateDir 'token.txt'
$pidPath = Join-Path $stateDir "reader-$Port.pid"
$baseUrl = "http://127.0.0.1:$Port"

function Get-DashboardToken {
    if (-not [string]::IsNullOrWhiteSpace($env:RUNS_DASHBOARD_TOKEN)) { return $env:RUNS_DASHBOARD_TOKEN.Trim() }
    if (Test-Path -LiteralPath $tokenPath -PathType Leaf) {
        $text = (Get-Content -Raw -Encoding UTF8 -LiteralPath $tokenPath)
        if ($text) { return $text.Trim() }
    }
    return $null
}

# Returns the HTTP status of GET /api/health, or 0 when nothing answers on the port.
function Get-HealthStatus {
    $headers = @{}
    $token = Get-DashboardToken
    if ($token) { $headers.Authorization = "Bearer $token" }
    try {
        $response = Invoke-WebRequest -Uri "$baseUrl/api/health" -Headers $headers -TimeoutSec 2 -SkipHttpErrorCheck
        return [int]$response.StatusCode
    }
    catch { return 0 }
}

function Get-ChildProcessIds {
    param([int]$ParentId)
    $children = @(Get-CimInstance Win32_Process -Filter "ParentProcessId = $ParentId" -ErrorAction SilentlyContinue)
    foreach ($child in $children) {
        $child.ProcessId
        Get-ChildProcessIds -ParentId $child.ProcessId
    }
}

function Test-IsReaderProcess {
    param([int]$ProcessId)
    $info = Get-CimInstance Win32_Process -Filter "ProcessId = $ProcessId" -ErrorAction SilentlyContinue
    return ($null -ne $info -and $info.CommandLine -like '*RunsReader.dll*')
}

function Stop-Reader {
    if (-not (Test-Path -LiteralPath $pidPath -PathType Leaf)) {
        Write-Host "No reader started by this script is recorded for port $Port."
        return
    }
    $recordedId = 0
    $null = [int]::TryParse((Get-Content -Raw -LiteralPath $pidPath).Trim(), [ref]$recordedId)
    if ($recordedId -gt 0 -and (Test-IsReaderProcess -ProcessId $recordedId)) {
        $ids = @(Get-ChildProcessIds -ParentId $recordedId) + $recordedId
        foreach ($id in $ids) { Stop-Process -Id $id -Force -ErrorAction SilentlyContinue }
        $deadline = (Get-Date).AddSeconds(5)
        while ((Get-Date) -lt $deadline -and (Get-Process -Id $recordedId -ErrorAction SilentlyContinue)) { Start-Sleep -Milliseconds 100 }
        Write-Host "Stopped reader (process $recordedId) on port $Port."
    }
    else { Write-Host "Recorded process $recordedId is not a running reader; removing the stale record." }
    Remove-Item -LiteralPath $pidPath -Force -ErrorAction SilentlyContinue
}

# Newest write time under $Path whose files match; $null when there are none.
function Get-NewestSourceTime {
    param([string]$Path, [string[]]$ExcludeDirs, [string[]]$Include)
    $newest = $null
    $files = Get-ChildItem -LiteralPath $Path -Recurse -File -Include $Include -ErrorAction SilentlyContinue
    foreach ($file in $files) {
        $skip = $false
        foreach ($dir in $ExcludeDirs) {
            if ($file.FullName.StartsWith((Join-Path $Path $dir) + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { $skip = $true; break }
        }
        if (-not $skip -and ($null -eq $newest -or $file.LastWriteTimeUtc -gt $newest)) { $newest = $file.LastWriteTimeUtc }
    }
    return $newest
}

function Test-BuildNeeded {
    $needWeb = -not (Test-Path -LiteralPath $webIndex -PathType Leaf)
    if (-not $needWeb) {
        $newest = Get-NewestSourceTime -Path $webDir -ExcludeDirs @('node_modules', 'dist') -Include @('*.ts', '*.tsx', '*.css', '*.json', '*.html', '*.mjs')
        $needWeb = ($null -ne $newest -and $newest -gt (Get-Item -LiteralPath $webIndex).LastWriteTimeUtc)
    }
    $needServer = -not (Test-Path -LiteralPath $readerDll -PathType Leaf)
    if (-not $needServer) {
        $newest = Get-NewestSourceTime -Path $serverDir -ExcludeDirs @('bin', 'obj') -Include @('*.cs', '*.csproj')
        $needServer = ($null -ne $newest -and $newest -gt (Get-Item -LiteralPath $readerDll).LastWriteTimeUtc)
    }
    return [pscustomobject]@{ Web = $needWeb; Server = $needServer }
}

try {
    if ($Stop) { Stop-Reader; exit 0 }

    Write-Host "Runs root: $runsRoot"
    $status = Get-HealthStatus
    if ($status -eq 200) {
        Write-Host "Reader already running on $baseUrl."
    }
    elseif ($status -ne 0) {
        throw "Something already listens on $baseUrl but /api/health answered HTTP $status. Use another -Port, or stop that process (reader started here: -Stop)."
    }
    else {
        $need = Test-BuildNeeded
        if ($need.Web -or $need.Server) {
            $buildArgs = @('-NoProfile', '-File', $buildScript)
            if (-not $need.Web) { $buildArgs += '-SkipWeb' }
            if (-not $need.Server) { $buildArgs += '-SkipServer' }
            Write-Host 'Build is missing or out of date; building.'
            & (Get-Process -Id $PID).Path @buildArgs
            if ($LASTEXITCODE -ne 0) { throw 'Build failed; see the messages above.' }
        }
        if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'The .NET runtime (dotnet) was not found on PATH.' }

        New-Item -ItemType Directory -Force -Path $stateDir | Out-Null
        $readerArgs = @($readerDll, '--port', "$Port", '--kit-root', $kitRoot)
        # No output redirection on purpose: redirecting makes the reader inherit this script's own stdout/stderr pipes,
        # so a caller that captures this script's output (an AI tool, CI) would wait until the reader exits.
        $process = Start-Process -FilePath 'dotnet' -ArgumentList $readerArgs -WindowStyle Hidden -PassThru
        Set-Content -LiteralPath $pidPath -Value $process.Id -Encoding ASCII
        Write-Host "Started reader (process $($process.Id)); waiting for /api/health."

        $deadline = (Get-Date).AddSeconds(15)
        $ready = $false
        while ((Get-Date) -lt $deadline) {
            if ($process.HasExited) { break }
            if ((Get-HealthStatus) -eq 200) { $ready = $true; break }
            Start-Sleep -Milliseconds 250
        }
        if (-not $ready) {
            if (-not $process.HasExited) { Stop-Reader }
            else { Remove-Item -LiteralPath $pidPath -Force -ErrorAction SilentlyContinue }
            $detail = ''
            $detail = "To see its errors, run it in the foreground: dotnet `"$readerDll`" --port $Port --kit-root `"$kitRoot`""
            throw "The reader did not answer /api/health within 15 seconds. $detail"
        }
    }

    $token = Get-DashboardToken
    if ([string]::IsNullOrWhiteSpace($token)) { throw "Reader is running but no token was found (RUNS_DASHBOARD_TOKEN or $tokenPath)." }
    if ($NoOpen) {
        Write-Host "Dashboard URL: $baseUrl/ (run without -NoOpen to open it signed in)"
        exit 0
    }
    Start-Process "$baseUrl/#token=$([Uri]::EscapeDataString($token))" | Out-Null
    Write-Host "Opened the dashboard at $baseUrl/"
    exit 0
}
catch {
    [Console]::Error.WriteLine("Start-RunsDashboard failed: $($_.Exception.Message)")
    exit 1
}
