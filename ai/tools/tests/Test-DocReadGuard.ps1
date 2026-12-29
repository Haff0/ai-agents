# Tests of ai/hooks/doc-read-guard.ps1 against a temporary workspace with a docs dir and closed folders.
# Run: pwsh -NoProfile -File ai/tools/tests/Test-DocReadGuard.ps1   (or powershell.exe -File ...)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\..\hooks\doc-read-guard.ps1')

function New-Workspace {
    param([string]$Path, [string[]]$Deny)
    New-Item -ItemType Directory -Force -Path "$Path/ai", "$Path/.claude", "$Path/docs/plans/active", "$Path/docs/plans/done-verified", "$Path/docs/archive", "$Path/docs/temp", "$Path/src" | Out-Null
    $project = @{ paths = @{ docsDir = 'docs'; plansDir = 'docs/plans'; planTasksDir = 'docs/plan-tasks' } }
    Set-Content -LiteralPath "$Path/ai/project.json" -Value ($project | ConvertTo-Json -Depth 4)
    Set-Content -LiteralPath "$Path/.claude/settings.json" -Value (@{ permissions = @{ deny = $Deny } } | ConvertTo-Json -Depth 4)
    Set-Content -LiteralPath "$Path/docs/small.md" -Value 'small'
    Set-Content -LiteralPath "$Path/docs/big.md" -Value ('x' * 50KB)
}

$temp = (Join-Path ([IO.Path]::GetTempPath()) "doc-read-guard-test-$([guid]::NewGuid().ToString('N'))") -replace '\\', '/'
$ws = "$temp/ws"
$open = "$temp/open"
$deny = @('Read(./docs/plans/done-verified/**)', 'Read(./docs/temp/**)', 'Read(./docs/archive/**)', 'Read(./Sql/connect/**)', 'Bash(some-tool *)')
New-Workspace $ws $deny
New-Workspace $open @()

$script:passed = 0
$script:failed = 0
function Assert-Verdict {
    param([string]$Tool, [hashtable]$ToolInput, [int]$Expected, [string]$Cwd = $ws, [string]$Root = $ws)
    $payload = @{ session_id = 'sid'; cwd = $Cwd; tool_name = $Tool; tool_input = $ToolInput }
    $r = Invoke-DocReadGuard -RawJson ($payload | ConvertTo-Json -Compress -Depth 5) -Root $Root
    if ($r.ExitCode -eq $Expected) { $script:passed++; return }
    $script:failed++
    Write-Host "FAIL: expected $Expected, got $($r.ExitCode): $Tool $($ToolInput.Values -join ' | ') $($r.StdErr)"
}

try {
    # --- Read ---
    Assert-Verdict 'Read' @{ file_path = "$ws/docs/big.md" } 2
    Assert-Verdict 'Read' @{ file_path = "$ws/docs/big.md"; limit = 100 } 0
    Assert-Verdict 'Read' @{ file_path = "$ws/docs/big.md"; offset = 10 } 0
    Assert-Verdict 'Read' @{ file_path = "$ws/docs/small.md" } 0
    Assert-Verdict 'Read' @{ file_path = "$ws/docs/missing.md" } 0

    # --- Grep ---
    Assert-Verdict 'Grep' @{ pattern = 'x'; path = "$ws/docs" } 2
    Assert-Verdict 'Grep' @{ pattern = 'x'; path = "$ws/docs/plans" } 2
    Assert-Verdict 'Grep' @{ pattern = 'x'; path = "$ws/docs"; glob = '*.md' } 0
    Assert-Verdict 'Grep' @{ pattern = 'x'; path = "$ws/src" } 0
    Assert-Verdict 'Grep' @{ pattern = 'x' } 0
    Assert-Verdict 'Grep' @{ pattern = 'x'; path = "$ws/docs/plans/active"; glob = '*.md' } 0
    Assert-Verdict 'Grep' @{ pattern = 'x'; path = "$ws/docs/archive" } 2
    Assert-Verdict 'Grep' @{ pattern = 'x'; path = "$ws/docs/archive/sub"; glob = '*.md' } 2
    Assert-Verdict 'Grep' @{ pattern = 'x'; path = "$ws/docs/plans/done-verified"; glob = '*.md' } 2
    Assert-Verdict 'Grep' @{ pattern = 'x'; path = 'docs/temp' } 2
    Assert-Verdict 'Grep' @{ pattern = 'x'; path = ("$ws/docs/temp" -replace '/', '\') } 2
    Assert-Verdict 'Grep' @{ pattern = 'x'; glob = 'docs/archive/**/*.md' } 2
    Assert-Verdict 'Grep' @{ pattern = 'docs/archive' ; path = "$ws/src" } 0
    Assert-Verdict 'Grep' @{ pattern = 'x' } 2 "$ws/docs/temp"
    # Only a folder that is closed by a rule counts; an open workspace has none.
    Assert-Verdict 'Grep' @{ pattern = 'x'; path = "$open/docs/archive"; glob = '*.md' } 0 $open $open

    # --- Glob ---
    Assert-Verdict 'Glob' @{ pattern = '**/*.md' } 0
    Assert-Verdict 'Glob' @{ pattern = 'docs/plans/*.md' } 0
    Assert-Verdict 'Glob' @{ pattern = '*'; path = "$ws/docs/temp" } 2
    Assert-Verdict 'Glob' @{ pattern = 'docs/archive/**/*.md' } 2
    Assert-Verdict 'Glob' @{ pattern = "$ws/docs/plans/done-verified/*" } 2
    Assert-Verdict 'Glob' @{ pattern = 'docs/archive.md' } 0

    # --- shell: blocked ---
    foreach ($tool in 'PowerShell', 'Bash', 'Monitor', 'mcp__terminal__run_in_terminal') {
        Assert-Verdict $tool @{ command = 'rg x docs/archive' } 2
    }
    Assert-Verdict 'PowerShell' @{ command = 'Get-ChildItem docs\archive -Recurse' } 2
    Assert-Verdict 'PowerShell' @{ command = "Select-String -Path '$ws/docs/temp/*.md' -Pattern x" } 2
    Assert-Verdict 'Bash' @{ command = 'grep -rn x docs/plans/done-verified' } 2
    Assert-Verdict 'Bash' @{ command = 'cd docs && ls docs/temp' } 2
    Assert-Verdict 'PowerShell' @{ command = 'Get-Content docs/*.md' } 2
    Assert-Verdict 'Bash' @{ command = 'cat docs/plans/*' } 2

    # --- shell: allowed ---
    Assert-Verdict 'PowerShell' @{ command = 'Get-ChildItem src' } 0
    Assert-Verdict 'PowerShell' @{ command = 'rg x docs/plans/active' } 0
    Assert-Verdict 'PowerShell' @{ command = 'rg x docs/archive.md' } 0
    Assert-Verdict 'PowerShell' @{ command = 'Get-Content docs/small.md' } 0
    Assert-Verdict 'PowerShell' @{ command = 'Set-Content docs/temp/note.md x' } 0
    Assert-Verdict 'PowerShell' @{ command = 'Remove-Item docs/archive/old.md' } 0
    Assert-Verdict 'Bash' @{ command = 'rg x docs/archive' } 0 $open $open
    Assert-Verdict 'Edit' @{ file_path = "$ws/docs/archive/a.md" } 0

    # --- failure: the hook never blocks on its own error ---
    Assert-Verdict 'Grep' @{ pattern = 'x'; path = 'docs/temp' } 1 $ws "$temp/missing"
    $r = Invoke-DocReadGuard -RawJson 'not json' -Root $ws
    if ($r.ExitCode -eq 1) { $script:passed++ } else { $script:failed++; Write-Host "FAIL: unreadable payload gave $($r.ExitCode)" }
}
finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
}

Write-Host "passed $script:passed, failed $script:failed"
if ($script:failed -gt 0) { exit 1 }
