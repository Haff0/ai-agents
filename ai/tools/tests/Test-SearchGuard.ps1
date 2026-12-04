# Tests of ai/hooks/search-guard-hook.ps1 against a temporary workspace with folders inside and outside it.
# Run: pwsh -NoProfile -File ai/tools/tests/Test-SearchGuard.ps1   (or powershell.exe -File ...)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\..\hooks\search-guard-hook.ps1')

$temp = (Join-Path ([IO.Path]::GetTempPath()) "search-guard-test-$([guid]::NewGuid().ToString('N'))") -replace '\\', '/'
$ws = "$temp/ws"
$other = "$temp/other"
$memory = "$temp/projects/p/memory"
New-Item -ItemType Directory -Force -Path "$ws/src/app", $other, $memory, "$ws/.claude/worktrees/copy" | Out-Null
Set-Content -LiteralPath "$other/one.txt" -Value 'x'
$otherBash = '/' + $other.Substring(0, 1).ToLowerInvariant() + $other.Substring(2)
$otherWindows = $other -replace '/', '\'

$script:passed = 0
$script:failed = 0
function Assert-Verdict {
    param([string]$Tool, [hashtable]$ToolInput, [int]$Expected, [string]$Cwd = $ws, [string]$Root = $ws)
    $payload = @{ session_id = 'sid'; transcript_path = "$temp/projects/p/sid.jsonl"; cwd = $Cwd; tool_name = $Tool; tool_input = $ToolInput }
    $r = Invoke-SearchGuard -RawJson ($payload | ConvertTo-Json -Compress -Depth 5) -Root $Root
    if ($r.ExitCode -eq $Expected) { $script:passed++; return }
    $script:failed++
    Write-Host "FAIL: expected $Expected, got $($r.ExitCode): $Tool $($ToolInput.Values -join ' | ') $($r.StdErr)"
}

try {
    # --- Glob and Grep ---
    Assert-Verdict 'Grep' @{ pattern = 'x' } 0
    Assert-Verdict 'Grep' @{ pattern = 'x'; path = "$ws/src" } 0
    Assert-Verdict 'Grep' @{ pattern = 'x'; path = $other } 2
    Assert-Verdict 'Grep' @{ pattern = 'x'; path = $temp } 2
    Assert-Verdict 'Grep' @{ pattern = 'x'; path = "$other/one.txt" } 0
    Assert-Verdict 'Grep' @{ pattern = 'x'; path = $memory } 0
    Assert-Verdict 'Grep' @{ pattern = 'x' } 2 $other
    Assert-Verdict 'Glob' @{ pattern = '**/*.cs' } 0
    Assert-Verdict 'Glob' @{ pattern = "$ws/src/**/*.cs" } 0
    Assert-Verdict 'Glob' @{ pattern = "$other/**/*" } 2
    Assert-Verdict 'Glob' @{ pattern = '../other/*' } 2
    Assert-Verdict 'Glob' @{ pattern = '*'; path = $other } 2

    # --- shell: allowed ---
    Assert-Verdict 'PowerShell' @{ command = 'Get-ChildItem' } 0
    Assert-Verdict 'PowerShell' @{ command = "Get-ChildItem -Recurse -Path '$ws/src' | Select-String 'a|b'" } 0
    Assert-Verdict 'PowerShell' @{ command = "Select-String -Path '$other/one.txt' -Pattern x" } 0
    Assert-Verdict 'PowerShell' @{ command = "Get-Content '$other/one.txt'" } 0
    Assert-Verdict 'PowerShell' @{ command = 'findstr /s /i /d src *.cs' } 0
    Assert-Verdict 'PowerShell' @{ command = 'Get-Process | where Name -eq x' } 0
    Assert-Verdict 'PowerShell' @{ command = "Get-ChildItem > '$other/list.txt'" } 0
    Assert-Verdict 'Bash' @{ command = 'rg -n "\d+/\w" src' } 0
    Assert-Verdict 'Bash' @{ command = 'grep -rn "/" src 2>/dev/null' } 0
    Assert-Verdict 'Bash' @{ command = 'rg "/api/v1" src -g "*.cs"' } 0
    Assert-Verdict 'Bash' @{ command = 'curl https://example.test/a | grep x' } 0
    Assert-Verdict 'Bash' @{ command = "cd $other && rg x '$ws/src'" } 0

    # --- shell: blocked ---
    Assert-Verdict 'PowerShell' @{ command = "Get-ChildItem '$other'" } 2
    Assert-Verdict 'PowerShell' @{ command = "Get-ChildItem -Path:$otherWindows -Recurse" } 2
    Assert-Verdict 'PowerShell' @{ command = "Get-ChildItem src,$other" } 2
    Assert-Verdict 'PowerShell' @{ command = "(Get-ChildItem $other).Count" } 2
    Assert-Verdict 'PowerShell' @{ command = "Select-String -Path '$other/*.txt' -Pattern x" } 2
    Assert-Verdict 'PowerShell' @{ command = 'ls ..' } 2
    Assert-Verdict 'PowerShell' @{ command = 'gci $env:USERPROFILE' } 2
    Assert-Verdict 'PowerShell' @{ command = "Set-Location '$other'; rg x" } 2
    Assert-Verdict 'PowerShell' @{ command = "pwsh -File ai/tools/git/Invoke-Git.ps1 -C '$other' grep x" } 2
    Assert-Verdict 'PowerShell' @{ command = 'rg x' } 2 $other
    Assert-Verdict 'Bash' @{ command = "find $otherBash -name '*.ts'" } 2
    Assert-Verdict 'Bash' @{ command = 'ls ~' } 2
    Assert-Verdict 'Bash' @{ command = 'grep -r x "$HOME"/.' } 2
    Assert-Verdict 'Bash' @{ command = 'find / -name x' } 2
    Assert-Verdict 'Bash' @{ command = "cd .. && ls" } 2
    Assert-Verdict 'Monitor' @{ command = "ls '$other'" } 2
    Assert-Verdict 'mcp__terminal__run_in_terminal' @{ command = "dir $otherWindows" } 2

    # --- scope and failures ---
    Assert-Verdict 'Grep' @{ pattern = 'x'; path = "$ws/src" } 0 "$ws/.claude/worktrees/copy" "$ws/.claude/worktrees/copy"
    Assert-Verdict 'Read' @{ file_path = "$other/one.txt" } 0
    $bad = Invoke-SearchGuard -RawJson 'not json' -Root $ws
    if ($bad.ExitCode -eq 2) { $script:passed++ } else { $script:failed++; Write-Host 'FAIL: unreadable payload blocks' }
}
finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
}

Write-Host "passed $script:passed, failed $script:failed"
if ($script:failed -gt 0) { exit 1 }
