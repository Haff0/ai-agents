<#
.SYNOPSIS
  Runs agent-gateway directly: loads .env, builds when needed, then passes every argument through.
.DESCRIPTION
  - Key variables are read from ai/tools/agent-gateway/.env (git-ignored) into this process only, so a new terminal is not required.
    Variables already set in the environment win over the file.
  - The config defaults to ai/tools/agent-gateway/gateway.json unless AGENT_GATEWAY_CONFIG or --config is given.
  - ConnectAI is cloned by Get-ConnectAI.ps1 when external/ConnectAI is missing; the project is built when the
    output is missing or older than a source file.
.EXAMPLE
  pwsh ai/tools/agent-gateway/scripts/agent-gateway.ps1 validate
  pwsh ai/tools/agent-gateway/scripts/agent-gateway.ps1 run --combo free-pool --prompt "Reply with the single word OK."
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dll = Join-Path $root 'bin/Release/net10.0/agent-gateway.dll'

function Import-DotEnv([string]$path) {
    if (-not (Test-Path $path)) { return }
    foreach ($line in Get-Content $path) {
        $text = $line.Trim()
        if ($text -eq '' -or $text.StartsWith('#') -or -not $text.Contains('=')) { continue }
        $name, $value = $text -split '=', 2
        $name = $name.Trim()
        $value = $value.Trim().Trim('"').Trim("'")
        if ($value -ne '' -and -not [Environment]::GetEnvironmentVariable($name)) {
            [Environment]::SetEnvironmentVariable($name, $value, 'Process')
        }
    }
}

function Test-BuildNeeded {
    if (-not (Test-Path $dll)) { return $true }
    $built = (Get-Item $dll).LastWriteTimeUtc
    $sources = Get-ChildItem (Join-Path $root 'src') -Filter *.cs -Recurse
    $sources += Get-Item (Join-Path $root 'AgentGateway.csproj')
    return [bool]($sources | Where-Object { $_.LastWriteTimeUtc -gt $built })
}

if (-not (Test-Path (Join-Path $root 'external/ConnectAI/ConnectAI.csproj'))) {
    & (Join-Path $PSScriptRoot 'Get-ConnectAI.ps1')
}

if (Test-BuildNeeded) {
    dotnet build (Join-Path $root 'AgentGateway.csproj') -c Release --nologo -v quiet | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
}

Import-DotEnv (Join-Path $root '.env')
if (-not $env:AGENT_GATEWAY_CONFIG) {
    $local = Join-Path $root 'gateway.json'
    if (Test-Path $local) { $env:AGENT_GATEWAY_CONFIG = $local }
}

dotnet $dll @args
exit $LASTEXITCODE
