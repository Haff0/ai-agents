# Tests of ai/hooks/format-guard-hook.ps1 (pack dotnet): the formatter is never run directly.
# Run: pwsh -NoProfile -File ai/tools/tests/Test-FormatGuard.ps1   (or powershell.exe -File ...)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..')) -replace '\\', '/'
. (Join-Path $PSScriptRoot '..\..\hooks\format-guard-hook.ps1')

$script:passed = 0
$script:failed = 0
function Assert-Verdict {
    param([string]$Tool, [string]$Command, [int]$Expected)
    $payload = @{ session_id = 'sid'; cwd = $root; tool_name = $Tool; tool_input = @{ command = $Command } }
    $r = Invoke-FormatGuard -RawJson ($payload | ConvertTo-Json -Compress -Depth 5)
    if ($r.ExitCode -eq $Expected) { $script:passed++; return }
    $script:failed++
    Write-Host "FAIL: expected $Expected, got $($r.ExitCode): $Tool $Command $($r.StdErr)"
}

# --- blocked ---
foreach ($tool in 'PowerShell', 'Bash', 'Monitor', 'mcp__terminal__run_in_terminal') {
    Assert-Verdict $tool 'dotnet csharpier format src/A.cs' 2
}
Assert-Verdict 'PowerShell' 'dotnet csharpier format .' 2
Assert-Verdict 'PowerShell' 'dotnet csharpier --no-cache format x.cs' 2
Assert-Verdict 'PowerShell' 'dotnet-csharpier format x.cs' 2
Assert-Verdict 'PowerShell' 'dotnet tool run dotnet-csharpier format .' 2
Assert-Verdict 'PowerShell' 'csharpier format .' 2
Assert-Verdict 'PowerShell' '.\tools\csharpier.exe format x.cs' 2
Assert-Verdict 'PowerShell' '& dotnet csharpier format x.cs' 2
Assert-Verdict 'PowerShell' 'Get-Date; dotnet csharpier format x.cs' 2
Assert-Verdict 'Bash' 'cd src && dotnet csharpier format .' 2
Assert-Verdict 'Bash' 'DOTNET csharpier FORMAT x.cs' 2
Assert-Verdict 'PowerShell' 'pwsh -NoProfile -Command "dotnet csharpier format x.cs"' 2
Assert-Verdict 'Bash' "bash -c 'csharpier format .'" 2

# --- allowed ---
Assert-Verdict 'PowerShell' 'pwsh -NoProfile -File ai/tools/Format-ChangedCSharp.ps1 src/A.cs' 0
Assert-Verdict 'PowerShell' 'dotnet csharpier check .' 0
Assert-Verdict 'PowerShell' 'dotnet tool restore' 0
Assert-Verdict 'PowerShell' 'dotnet csharpier --version' 0
Assert-Verdict 'Bash' 'rg "dotnet csharpier format" ai' 0
Assert-Verdict 'PowerShell' 'Select-String -Pattern "csharpier format" -Path ai/rules/*.md' 0
Assert-Verdict 'PowerShell' 'echo csharpier format' 0
Assert-Verdict 'PowerShell' 'Get-Date' 0
Assert-Verdict 'Read' 'dotnet csharpier format x.cs' 0

$r = Invoke-FormatGuard -RawJson 'not json'
if ($r.ExitCode -eq 1) { $script:passed++ } else { $script:failed++; Write-Host "FAIL: unreadable payload gave $($r.ExitCode)" }

# --- through the dispatcher, as the registered hook runs it ---
$exe = (Get-Process -Id $PID).Path
$env:CLAUDE_PROJECT_DIR = $root
# The dispatcher also audits shell commands; keep the test command out of the real audit log.
$env:AI_SHELL_AUDIT_DIR = Join-Path ([IO.Path]::GetTempPath()) "format-guard-audit-$([guid]::NewGuid().ToString('N'))"
$payload = @{ session_id = 'test'; cwd = $root; tool_name = 'PowerShell'; tool_input = @{ command = 'dotnet csharpier format x.cs' } } | ConvertTo-Json -Compress -Depth 5
$out = $payload | & $exe -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot '..\..\hooks\pre-tool-hook.ps1') 2>&1 | Out-String
if ($LASTEXITCODE -eq 2 -and $out -match 'format-guard') { $script:passed++ } else { $script:failed++; Write-Host "FAIL: dispatcher did not block (exit=$LASTEXITCODE): $out" }

Write-Host "passed $script:passed, failed $script:failed"
if ($script:failed -gt 0) { exit 1 }
