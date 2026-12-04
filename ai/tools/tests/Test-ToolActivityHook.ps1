# Automated test of ai/hooks/tool-activity-hook.ps1 (direct and through pre-tool-hook.ps1).
# Verifies Read, Search (Grep/Glob), Write (Edit), Invoke (Agent + cross-AI shell), Jira key inference,
# secret masking, and Windows PowerShell 5.1 compatibility.
# Run with: pwsh -NoProfile -File ai/tools/tests/Test-ToolActivityHook.ps1
$ErrorActionPreference = 'Stop'

$preHook = (Resolve-Path (Join-Path $PSScriptRoot '..\..\hooks\pre-tool-hook.ps1')).Path
$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('tool-act-test-' + [guid]::NewGuid().ToString('N'))
$runsDir = Join-Path $tempRoot 'runs'
$auditDir = Join-Path $tempRoot 'audit'
New-Item -ItemType Directory -Force -Path $runsDir, $auditDir | Out-Null

$oldRuns = $env:AI_RUNS_DIR
$oldAudit = $env:AI_SHELL_AUDIT_DIR
$oldRunId = $env:AI_TASK_RUN_ID
$failures = 0

function Check([string]$Name, [bool]$Ok, $Detail = '') {
    if ($Ok) { Write-Host "PASS  $Name" }
    else { Write-Host "FAIL  $Name  $Detail"; $script:failures++ }
}

function Send-HookPayload($Payload, [string]$ShellExe = 'pwsh') {
    $env:AI_RUNS_DIR = $runsDir
    $env:AI_SHELL_AUDIT_DIR = $auditDir
    $json = $Payload | ConvertTo-Json -Compress -Depth 6
    $out = $json | & $ShellExe -NoProfile -File $preHook 2>&1 | Out-String
    return [pscustomobject]@{ Exit = $LASTEXITCODE; Output = $out }
}

try {
    Remove-Item Env:\AI_TASK_RUN_ID -ErrorAction SilentlyContinue

    # 1. Read inside a Jira task worktree infers runId from path.
    $r1 = Send-HookPayload @{
        tool_name  = 'Read'
        cwd        = $tempRoot
        session_id = 'sess-1'
        tool_input = @{ file_path = 'worktree/wt-Demo/abc-456-fix/src/Order.cs'; offset = 10; limit = 50 }
    }
    Check 'Read inside wt-Demo/abc-456-fix passes (exit 0)' ($r1.Exit -eq 0) $r1.Output

    # 2. Grep search with secret-like token masks the token.
    $r2 = Send-HookPayload @{
        tool_name  = 'Grep'
        cwd        = 'worktree/wt-Demo/abc-456-fix'
        session_id = 'sess-1'
        tool_input = @{ pattern = 'api_key=sk-1234567890abcdef1234567890'; path = 'src' }
    }
    Check 'Grep passes (exit 0)' ($r2.Exit -eq 0) $r2.Output

    # 3. Edit write never logs new_string content, only file path.
    $r3 = Send-HookPayload @{
        tool_name  = 'Edit'
        cwd        = 'worktree/wt-Demo/abc-456-fix'
        session_id = 'sess-1'
        tool_input = @{ file_path = 'worktree/wt-Demo/abc-456-fix/src/Order.cs'; old_string = 'a'; new_string = 'SECRET_CODE_BODY_NEVER_LOG' }
    }
    Check 'Edit passes (exit 0)' ($r3.Exit -eq 0) $r3.Output

    # 4. Agent invoke logged under category invoke.
    $r4 = Send-HookPayload @{
        tool_name  = 'Agent'
        cwd        = 'worktree/wt-Demo/abc-456-fix'
        session_id = 'sess-1'
        tool_input = @{ subagent_type = 'repo-explorer'; description = 'Find payment callers' }
    }
    Check 'Agent invoke passes (exit 0)' ($r4.Exit -eq 0) $r4.Output

    # 5. Verify Windows PowerShell 5.1 compatibility if powershell.exe exists.
    $ps51 = Get-Command powershell.exe -ErrorAction SilentlyContinue
    if ($ps51) {
        $r5 = Send-HookPayload @{
            tool_name  = 'Glob'
            cwd        = 'worktree/wt-Demo/abc-456-fix'
            session_id = 'sess-1'
            tool_input = @{ pattern = '**/*.cs'; path = 'src' }
        } -ShellExe 'powershell.exe'
        Check 'Windows PowerShell 5.1 runs pre-tool-hook + tool-activity-hook cleanly' ($r5.Exit -eq 0) $r5.Output
    }

    $actPath = Join-Path $runsDir 'abc-456\activity.jsonl'
    $statePath = Join-Path $runsDir 'abc-456\state.json'
    Check 'activity.jsonl and state.json created under inferred Jira key abc-456' ((Test-Path -LiteralPath $actPath) -and (Test-Path -LiteralPath $statePath))

    $rawAct = Get-Content -Raw -LiteralPath $actPath
    $entries = @(Get-Content -LiteralPath $actPath | Where-Object { $_ } | ForEach-Object { $_ | ConvertFrom-Json })
    $cats = @($entries | ForEach-Object { $_.category })
    Check 'recorded read, search, write, and invoke categories' (
        ($cats -contains 'read') -and ($cats -contains 'search') -and ($cats -contains 'write') -and ($cats -contains 'invoke')
    ) ($cats -join ',')
    Check 'secrets and file edit bodies are absent from activity.jsonl' (
        ($rawAct -notmatch 'sk-1234567890abcdef1234567890') -and ($rawAct -notmatch 'SECRET_CODE_BODY_NEVER_LOG')
    ) $rawAct

    $state = Get-Content -Raw -LiteralPath $statePath | ConvertFrom-Json
    Check 'state.json tracks activityCount and lastActivity' ($state.activityCount -ge 4 -and $null -ne $state.lastActivity) ($state | ConvertTo-Json -Compress)

    # 6. Fallback to _session when no Jira key or active run exists.
    $r6 = Send-HookPayload @{
        tool_name  = 'Read'
        cwd        = $tempRoot
        session_id = 'sess-2'
        tool_input = @{ file_path = 'README.md' }
    }
    Check 'unscoped Read falls back to _session run' ($r6.Exit -eq 0 -and (Test-Path -LiteralPath (Join-Path $runsDir '_session\activity.jsonl')))
}
finally {
    if ($null -eq $oldRuns) { Remove-Item Env:\AI_RUNS_DIR -ErrorAction SilentlyContinue } else { $env:AI_RUNS_DIR = $oldRuns }
    if ($null -eq $oldAudit) { Remove-Item Env:\AI_SHELL_AUDIT_DIR -ErrorAction SilentlyContinue } else { $env:AI_SHELL_AUDIT_DIR = $oldAudit }
    if ($null -eq $oldRunId) { Remove-Item Env:\AI_TASK_RUN_ID -ErrorAction SilentlyContinue } else { $env:AI_TASK_RUN_ID = $oldRunId }
    Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failures -gt 0) { Write-Host "$failures check(s) FAILED"; exit 1 }
Write-Host 'All checks passed'
