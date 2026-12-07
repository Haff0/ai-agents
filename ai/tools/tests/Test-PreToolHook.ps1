# Tests of ai/hooks/pre-tool-hook.ps1, run as child processes with the command registered in .claude/settings.json.
# Run: pwsh -NoProfile -File ai/tools/tests/Test-PreToolHook.ps1   (or powershell.exe -File ...)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..')) -replace '\\', '/'
$project = Get-Content -Raw -LiteralPath "$root/ai/project.json" | ConvertFrom-Json
$settings = Get-Content -Raw -LiteralPath "$root/.claude/settings.json" | ConvertFrom-Json
$entries = @($settings.hooks.PreToolUse)
$command = [string]$entries[0].hooks[0].command
$repoPath = "$root/$($project.paths.reposDir)/$(@($project.repos)[0])"
$secretRead = "$root/$($project.paths.dbConnectDir)/any-file"

$temp = (Join-Path ([IO.Path]::GetTempPath()) "pre-tool-hook-test-$([guid]::NewGuid().ToString('N'))") -replace '\\', '/'
$auditDir = "$temp/audit"
$env:AI_SHELL_AUDIT_DIR = $auditDir
Remove-Item Env:\AI_SHELL_ROUTE -ErrorAction SilentlyContinue

$script:passed = 0
$script:failed = 0
function Assert {
    param([string]$Name, [bool]$Condition, [string]$Detail = '')
    if ($Condition) { $script:passed++ } else { $script:failed++; Write-Host "FAIL: $Name $Detail" }
}

function Invoke-Hook {
    param([string]$RawJson, [string]$ProjectDir = $root)
    $env:CLAUDE_PROJECT_DIR = $ProjectDir
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = (Get-Process -Id $PID).Path
    # Windows PowerShell writes progress records to stderr when the command is encoded.
    $script = "`$ProgressPreference = 'SilentlyContinue'; $command"
    $info.Arguments = "-NoProfile -NonInteractive -EncodedCommand $([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($script)))"
    $info.RedirectStandardInput = $true; $info.RedirectStandardOutput = $true; $info.RedirectStandardError = $true
    $info.UseShellExecute = $false
    $process = [Diagnostics.Process]::Start($info)
    $process.StandardInput.Write($RawJson); $process.StandardInput.Close()
    $out = $process.StandardOutput.ReadToEnd(); $err = $process.StandardError.ReadToEnd()
    $process.WaitForExit()
    return [pscustomobject]@{ Exit = $process.ExitCode; Out = $out.Trim(); Err = $err.Trim() }
}

function Invoke-Tool {
    param([string]$Tool, [hashtable]$ToolInput, [string]$ProjectDir = $root)
    $payload = @{ session_id = 'test'; tool_use_id = 'toolu_test'; cwd = $ProjectDir; tool_name = $Tool; tool_input = $ToolInput }
    return Invoke-Hook ($payload | ConvertTo-Json -Compress -Depth 5) $ProjectDir
}

function Assert-Exit {
    param([string]$Name, $Result, [int]$Expected, [string]$Pattern = '')
    $text = "$($Result.Out)`n$($Result.Err)"
    $ok = $Result.Exit -eq $Expected -and (-not $Pattern -or $text -match $Pattern)
    Assert $Name $ok "(exit=$($Result.Exit) out=$($Result.Out) err=$($Result.Err))"
}

function Get-AuditCount {
    return @(Get-ChildItem -LiteralPath $auditDir -Filter *.jsonl -ErrorAction SilentlyContinue | Get-Content).Count
}

function Assert-Audit {
    param([string]$Name, [scriptblock]$Call, [int]$Added)
    $before = Get-AuditCount
    $null = & $Call
    Assert $Name ((Get-AuditCount) - $before -eq $Added) "(records added: $((Get-AuditCount) - $before))"
}

# A copy of the guard files, so that a test can break one of them.
function New-HookCopy {
    param([string]$Name)
    $copy = "$temp/$Name"
    New-Item -ItemType Directory -Force -Path "$copy/ai/hooks", "$copy/ai/rules", "$copy/ai/tools/lib" | Out-Null
    Copy-Item "$root/ai/hooks/*.ps1" "$copy/ai/hooks"
    # The activity hook loads the run state library.
    Copy-Item "$root/ai/tools/lib/RunState.ps1" "$copy/ai/tools/lib"
    Copy-Item "$root/ai/rules/*.json" "$copy/ai/rules"
    Copy-Item "$root/ai/project.json" "$copy/ai"
    return $copy
}

function Set-Broken {
    param([string]$Copy, [string]$File)
    Set-Content -LiteralPath "$Copy/ai/hooks/$File" -Value 'function {'
}

try {
    # --- registration ---
    Assert 'one PreToolUse entry' ($entries.Count -eq 1 -and @($entries[0].hooks).Count -eq 1)
    foreach ($tool in 'PowerShell', 'Bash', 'Monitor', 'mcp__terminal__run_in_terminal', 'Read', 'Grep', 'Glob', 'Edit', 'Write', 'NotebookEdit') {
        Assert "matcher covers $tool" (@($entries[0].matcher -split '\|') -contains $tool)
    }

    # --- verdicts ---
    $r = Invoke-Tool 'PowerShell' @{ command = 'Get-ChildItem' }
    Assert 'ordinary command is silent' ($r.Exit -eq 0 -and -not $r.Out -and -not $r.Err) "(exit=$($r.Exit) out=$($r.Out) err=$($r.Err))"
    foreach ($tool in 'PowerShell', 'Bash', 'Monitor', 'mcp__terminal__run_in_terminal') {
        Assert-Exit "git guard blocks ($tool)" (Invoke-Tool $tool @{ command = 'git status' }) 2 'git-guard'
    }
    Assert-Exit 'build guard blocks' (Invoke-Tool 'PowerShell' @{ command = "dotnet build `"$repoPath`"" }) 2 'build-guard'
    Assert-Exit 'search guard blocks a search outside' (Invoke-Tool 'Glob' @{ pattern = '*'; path = "$root/.." }) 2 'search-guard'
    Assert-Exit 'search guard blocks a listing outside' (Invoke-Tool 'PowerShell' @{ command = 'Get-ChildItem ..' }) 2 'search-guard'
    Assert-Exit 'search guard allows the workspace' (Invoke-Tool 'Glob' @{ pattern = 'ai/*.json' }) 0
    Assert-Exit 'database guard blocks a read' (Invoke-Tool 'Read' @{ file_path = $secretRead }) 2 'db-guard'
    $r = Invoke-Tool 'PowerShell' @{ command = "git status; Get-Content '$secretRead'" }
    Assert 'every block reason is reported' ($r.Exit -eq 2 -and $r.Err -match 'db-guard' -and $r.Err -match 'git-guard') "(err=$($r.Err))"
    Assert-Exit 'ordinary read is allowed' (Invoke-Tool 'Read' @{ file_path = "$root/AGENTS.md" }) 0
    $docs = $project.paths.docsDir
    Assert-Exit 'docs guard blocks a search in a closed folder' (Invoke-Tool 'Grep' @{ pattern = 'x'; path = "$root/$docs/archive"; glob = '*.md' }) 2 'doc-read-guard'
    Assert-Exit 'docs guard blocks a shell search in a closed folder' (Invoke-Tool 'PowerShell' @{ command = "rg x $docs/archive" }) 2 'doc-read-guard'
    Assert-Exit 'docs guard allows a narrow search' (Invoke-Tool 'Grep' @{ pattern = 'x'; path = "$root/$docs"; glob = '*.md' }) 0
    foreach ($guardFile in 'ai/hooks/search-guard-hook.ps1', 'ai/tools/git/lib/GitGateway.ps1', 'ai/rules/git-guard-policy.json', 'ai/rules/shell-policy.json') {
        Assert-Exit "editing $guardFile asks" (Invoke-Tool 'Edit' @{ file_path = "$root/$guardFile" }) 0 '"permissionDecision":"ask"'
    }
    Assert-Exit 'writing a policy from a shell asks' (Invoke-Tool 'PowerShell' @{ command = 'Set-Content ai/rules/git-guard-policy.json x' }) 0 '"permissionDecision":"ask"'
    Assert-Exit 'editing the dispatcher asks' (Invoke-Tool 'Edit' @{ file_path = "$root/ai/hooks/pre-tool-hook.ps1" }) 0 '"permissionDecision":"ask"'
    Assert-Exit 'writing the dispatcher from a shell asks' (Invoke-Tool 'PowerShell' @{ command = 'Set-Content ai/hooks/pre-tool-hook.ps1 x' }) 0 '"permissionDecision":"ask"'
    Assert-Exit 'policy warning is passed on' (Invoke-Tool 'PowerShell' @{ command = 'Remove-Item -Recurse -Force C:\temp\x' }) 0 'systemMessage'
    $r = Invoke-Tool 'PowerShell' @{ command = 'Remove-Item ..\ai\hooks\db-guard-hook.ps1 -Recurse -Force' }
    Assert 'ask and warning are merged' ($r.Exit -eq 0 -and $r.Out -match '"permissionDecision":"ask"' -and $r.Out -match 'systemMessage') "(out=$($r.Out))"
    Assert-Exit 'unreadable payload blocks' (Invoke-Hook 'not json') 2

    # --- audit ---
    Assert-Audit 'shell command is audited' { Invoke-Tool 'PowerShell' @{ command = 'Get-Date' } } 1
    Assert-Audit 'blocked shell command is audited' { Invoke-Tool 'Bash' @{ command = 'git status' } } 1
    Assert-Audit 'Monitor is not audited' { Invoke-Tool 'Monitor' @{ command = 'Get-Date' } } 0
    Assert-Audit 'file read is not audited' { Invoke-Tool 'Read' @{ file_path = "$root/AGENTS.md" } } 0

    # --- failures ---
    $copy = New-HookCopy 'broken-git'
    Set-Broken $copy 'git-guard-hook.ps1'
    Assert-Exit 'broken git guard blocks shell' (Invoke-Tool 'PowerShell' @{ command = 'Get-Date' } $copy) 2 'git-guard'
    Assert-Exit 'broken git guard leaves reads' (Invoke-Tool 'Read' @{ file_path = "$copy/ai/project.json" } $copy) 0

    $copy = New-HookCopy 'broken-db'
    Set-Broken $copy 'db-guard-hook.ps1'
    Assert-Exit 'broken database guard blocks reads' (Invoke-Tool 'Read' @{ file_path = "$copy/ai/project.json" } $copy) 2 'db-guard'
    Assert-Exit 'broken database guard leaves edits' (Invoke-Tool 'Edit' @{ file_path = "$copy/ai/project.json" } $copy) 1 'db-guard'

    $copy = New-HookCopy 'broken-docs'
    Set-Broken $copy 'doc-read-guard.ps1'
    Assert-Exit 'broken docs guard never blocks' (Invoke-Tool 'Read' @{ file_path = "$copy/ai/project.json" } $copy) 1 'doc-read-guard'

    $copy = New-HookCopy 'no-optional-pack'
    Remove-Item -LiteralPath "$copy/ai/hooks/format-guard-hook.ps1" -ErrorAction SilentlyContinue
    $r = Invoke-Tool 'PowerShell' @{ command = 'Get-Date' } $copy
    Assert 'missing optional hook is skipped' ($r.Exit -eq 0 -and -not $r.Err) "(exit=$($r.Exit) err=$($r.Err))"

    $copy = New-HookCopy 'broken-audit'
    Set-Broken $copy 'shell-audit-hook.ps1'
    Assert-Exit 'broken audit never blocks' (Invoke-Tool 'PowerShell' @{ command = 'Get-Date' } $copy) 1 'shell-audit'
    $r = Invoke-Tool 'PowerShell' @{ command = 'Set-Content ai/hooks/db-guard-hook.ps1 x' } $copy
    Assert 'broken audit keeps ask' ($r.Exit -eq 0 -and $r.Out -match '"permissionDecision":"ask"' -and $r.Out -match 'shell-audit') "(exit=$($r.Exit) out=$($r.Out))"

    $copy = New-HookCopy 'broken-dispatcher'
    Set-Broken $copy 'pre-tool-hook.ps1'
    Assert-Exit 'broken dispatcher blocks' (Invoke-Tool 'PowerShell' @{ command = 'Get-Date' } $copy) 2
    Remove-Item -LiteralPath "$copy/ai/hooks/pre-tool-hook.ps1"
    Assert-Exit 'missing dispatcher blocks' (Invoke-Tool 'PowerShell' @{ command = 'Get-Date' } $copy) 2
}
finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
}

Write-Host "passed $script:passed, failed $script:failed"
if ($script:failed -gt 0) { exit 1 }
