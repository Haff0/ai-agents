# Runs a command, writes its full output to a log file and prints ONE short JSON line instead of the output:
#   exitCode, log (path), lineCount, summary (error lines, failed tests, totals) and tail (last lines).
# Use it for builds, tests and any command with long output so the log stays out of the AI context; open the log
# file with Grep or Read (offset/limit) only for specific lines. The exit code of the command is preserved.
# It does not replace the build rules (ai/rules/build-test.md) or the build guard hook; it only changes how the
# result is printed.
#
#   pwsh -NoProfile -File ai/tools/Invoke-Quiet.ps1 -Command "dotnet test X.csproj" [-WorkDir <dir>] [-Tail 20] [-LogFile <path>]
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Command,
    [string]$WorkDir,
    [int]$Tail = 20,
    [int]$MaxSummary = 20,
    [string]$LogFile
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib\QuietOutput.ps1')

if ($WorkDir -and -not (Test-Path -LiteralPath $WorkDir -PathType Container)) {
    [Console]::Out.WriteLine(([ordered]@{ ok = $false; exitCode = 2; error = "work dir not found: $WorkDir" } | ConvertTo-Json -Compress))
    exit 2
}
if (-not $LogFile) { $LogFile = Join-Path ([IO.Path]::GetTempPath()) ('ai-quiet-' + [guid]::NewGuid().ToString('N').Substring(0, 12) + '.log') }
$logDir = Split-Path -Parent $LogFile
if ($logDir -and -not (Test-Path -LiteralPath $logDir)) { New-Item -ItemType Directory -Force -Path $logDir | Out-Null }

$sw = [Diagnostics.Stopwatch]::StartNew()
$exit = 0
$ErrorActionPreference = 'Continue'
if ($WorkDir) { Push-Location -LiteralPath $WorkDir }
try {
    & pwsh -NoProfile -Command $Command 2>&1 | ForEach-Object { "$_" } | Out-File -LiteralPath $LogFile -Encoding utf8
    $exit = $LASTEXITCODE
}
finally { if ($WorkDir) { Pop-Location } }
if ($null -eq $exit) { $exit = 0 }

$lines = @()
if (Test-Path -LiteralPath $LogFile) { $lines = @(Get-Content -LiteralPath $LogFile) }
$sum = Get-QuietSummary -Lines $lines
$summaryLines = @($sum.Lines | Select-Object -First $MaxSummary | ForEach-Object { Limit-QuietLine $_ })
# The tail is skipped when the summary already is the tail (nothing recognisable in the log).
$tailLines = @(if (-not $sum.Fallback -and $Tail -gt 0) { $lines | Select-Object -Last $Tail | ForEach-Object { Limit-QuietLine $_ } })

$payload = [ordered]@{
    ok         = ($exit -eq 0)
    exitCode   = $exit
    durationMs = [int]$sw.ElapsedMilliseconds
    log        = $LogFile
    lineCount  = $lines.Count
    summary    = $summaryLines
    tail       = $tailLines
}
[Console]::Out.WriteLine(($payload | ConvertTo-Json -Compress -Depth 4))
exit $exit
