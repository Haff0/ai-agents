# Automated test of ai/tools/Invoke-Quiet.ps1 and ai/tools/lib/QuietOutput.ps1 with a generated 5000-line log.
# Calls no AI CLI and no network; writes only under the system temp directory.
# Run with: pwsh -NoProfile -File ai/tools/tests/Test-QuietOutput.ps1
$ErrorActionPreference = 'Stop'
$quiet = (Resolve-Path (Join-Path $PSScriptRoot '..\Invoke-Quiet.ps1')).Path
. (Join-Path $PSScriptRoot '..\lib\QuietOutput.ps1')
$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('quiet-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $tempRoot | Out-Null
$failures = 0
function Check([string]$Name, [bool]$Ok, $Detail = '') {
    if ($Ok) { Write-Host "PASS  $Name" }
    else { Write-Host "FAIL  $Name  $Detail"; $script:failures++ }
}

try {
    # Sample dotnet-style log: 5000 noise lines, 2 failed tests, 25 compile errors (some repeated), totals.
    $sample = Join-Path $tempRoot 'sample.log'
    $lines = [System.Collections.Generic.List[string]]::new()
    for ($i = 1; $i -le 4900; $i++) { $lines.Add("  noise line $i with some detail that is not interesting") }
    for ($i = 1; $i -le 25; $i++) { $lines.Add("src/File$i.cs($i,5): error CS10$($i.ToString('00')): Something is wrong $i [proj.csproj]") }
    $lines.Add('src/File1.cs(1,5): error CS1001: Something is wrong 1 [proj.csproj]')
    $lines.Add('  Failed Demo.Tests.AlphaTest [12 ms]')
    $lines.Add('  Error Message:')
    $lines.Add('   Assert.Equal() Failure: expected 1 but was 2')
    $lines.Add('  Stack Trace:')
    $lines.Add('  Failed Demo.Tests.BetaTest [3 ms]')
    for ($i = 1; $i -le 70; $i++) { $lines.Add("  trailing noise $i") }
    $lines.Add('Failed!  - Failed: 2, Passed: 10, Skipped: 0, Total: 12')
    $lines.Add('    25 Error(s)')
    [IO.File]::WriteAllLines($sample, $lines)
    $sampleLines = @(Get-Content -LiteralPath $sample)
    $sampleLine = $sampleLines.Count

    $cmd = "Get-Content -LiteralPath '$sample'; exit 3"
    $out = @(& pwsh -NoProfile -File $quiet -Command $cmd)
    $exit = $LASTEXITCODE
    $json = $null
    try { $json = ($out | Select-Object -Last 1) | ConvertFrom-Json } catch { }

    Check 'exit code of the command is preserved' ($exit -eq 3 -and $json -and $json.exitCode -eq 3 -and $json.ok -eq $false) ($out -join "`n")
    Check 'full log is written to the log file' ($json -and (Test-Path -LiteralPath $json.log) -and @(Get-Content -LiteralPath $json.log).Count -eq $sampleLine -and $json.lineCount -eq $sampleLine)
    $shownLines = if ($json) { @($json.summary).Count + @($json.tail).Count } else { 9999 }
    Check 'summary plus tail stays within 40 lines for a 5000-line log' ($json -and $shownLines -le 40) "lines=$shownLines"
    Check 'output is a single short JSON line' ($out.Count -eq 1 -and $out[0].Length -lt 6000) "count=$($out.Count) len=$($out[0].Length)"
    $summaryText = if ($json) { @($json.summary) -join "`n" } else { '' }
    Check 'summary names the failed tests with the first message line' ($summaryText -match 'FAIL Demo\.Tests\.AlphaTest: Assert\.Equal\(\) Failure' -and $summaryText -match 'FAIL Demo\.Tests\.BetaTest')
    Check 'summary has unique errors capped with a "more" note and the totals' ($summaryText -match 'CS1001' -and $summaryText -match 'more unique error' -and $summaryText -match 'Failed!')
    Check 'tail holds the last lines of the log' ($json -and (@($json.tail) -contains '    25 Error(s)'))
    Check 'noise lines stay out of the summary' ($summaryText -notmatch 'noise line 100 ')

    # Passing command with unrecognised output: fallback to last lines, exit 0.
    $out2 = @(& pwsh -NoProfile -File $quiet -Command '1..200 | ForEach-Object { "plain $_" }')
    $exit2 = $LASTEXITCODE
    $json2 = ($out2 | Select-Object -Last 1) | ConvertFrom-Json
    Check 'plain output falls back to the last lines and exits 0' ($exit2 -eq 0 -and $json2.ok -eq $true -and @($json2.summary).Count -eq 15 -and @($json2.summary)[-1] -eq 'plain 200' -and @($json2.tail).Count -eq 0)

    # Library: Get-DotnetSummary keeps its old shape (errors, failed tests, totals), Get-QuietDigest is bounded.
    $dotnet = @(Get-DotnetSummary $sample)
    Check 'Get-DotnetSummary returns at most 10 errors, failed tests and totals' ($dotnet.Count -le 35 -and ($dotnet -join "`n") -match 'FAIL Demo\.Tests\.AlphaTest' -and ($dotnet -join "`n") -match '25 Error\(s\)')
    $digest = Get-QuietDigest -Lines $sampleLines -MaxChars 3000
    Check 'Get-QuietDigest is bounded and keeps failed test names and the end of the log' ($digest.Length -le 3000 -and $digest -match 'AlphaTest' -and $digest -match '25 Error\(s\)') "len=$($digest.Length)"
    $digestSmall = Get-QuietDigest -Lines $sampleLines -MaxChars 600
    Check 'Get-QuietDigest respects a small budget' ($digestSmall.Length -le 600) "len=$($digestSmall.Length)"
    Check 'Get-QuietDigest of an empty log is empty' ((Get-QuietDigest -Lines @()) -eq '')

    # Bad work dir.
    $out3 = @(& pwsh -NoProfile -File $quiet -Command 'exit 0' -WorkDir (Join-Path $tempRoot 'missing'))
    Check 'missing WorkDir is reported with exit code 2' ($LASTEXITCODE -eq 2)
}
finally {
    Get-ChildItem -LiteralPath ([IO.Path]::GetTempPath()) -Filter 'ai-quiet-*.log' -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failures -gt 0) { Write-Host "$failures check(s) FAILED"; exit 1 }
Write-Host 'All checks passed'
