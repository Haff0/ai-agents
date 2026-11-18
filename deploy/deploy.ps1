# Run on the Linux deployment VM (PowerShell 7); no remote Docker context support.
$ErrorActionPreference = 'Stop'
& python3 (Join-Path $PSScriptRoot 'deployment.py') @args
exit $LASTEXITCODE
