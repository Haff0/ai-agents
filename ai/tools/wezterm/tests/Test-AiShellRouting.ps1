# Plan 047 Phase 3 test: needs a running WezTerm GUI. Creates a temporary AI-SHELL pane (own state file and audit dir),
# simulates what Claude does with the hook's rewritten command, then closes the pane.
# Usage: pwsh -File ai/tools/wezterm/tests/Test-AiShellRouting.ps1
$ErrorActionPreference = 'Stop'
$hook = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\hooks\shell-audit-hook.ps1')).Path
$session = (Resolve-Path (Join-Path $PSScriptRoot '..\session.ps1')).Path
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('ai-shell-route-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp | Out-Null
$env:AI_SHELL_AUDIT_DIR = Join-Path $tmp 'audit'
$env:AI_SHELL_STATE = Join-Path $tmp 'state.json'
$env:AI_SHELL_ROUTE = '1'
$pwsh = (Get-Process -Id $PID).Path
$wez = if ($env:AI_WEZTERM_EXE) { $env:AI_WEZTERM_EXE } else { Join-Path $env:ProgramFiles 'WezTerm\wezterm.exe' }

$failures = 0
function Assert($name, [bool]$ok, $detail = '') {
    if ($ok) { Write-Host "PASS  $name" } else { Write-Host "FAIL  $name  $detail"; $script:failures++ }
}

function Invoke-Hook([string]$Command, [string]$Id, [hashtable]$Extra = @{}) {
    $toolInput = @{ command = $Command } + $Extra
    $payload = @{ session_id = 'route-test'; tool_use_id = $Id; cwd = $repoRoot; hook_event_name = 'PreToolUse'; tool_name = 'PowerShell'; tool_input = $toolInput } | ConvertTo-Json -Compress
    $psi = New-Object Diagnostics.ProcessStartInfo
    $psi.FileName = $pwsh; $psi.Arguments = "-NoProfile -File `"$hook`""
    $psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true; $psi.UseShellExecute = $false
    $proc = [Diagnostics.Process]::Start($psi)
    $proc.StandardInput.Write($payload); $proc.StandardInput.Close()
    $out = $proc.StandardOutput.ReadToEnd(); $err = $proc.StandardError.ReadToEnd(); $proc.WaitForExit()
    return [pscustomobject]@{ Exit = $proc.ExitCode; Out = $out.Trim(); Err = $err.Trim() }
}

# Runs the rewritten command the way Claude's PowerShell tool would: in a fresh pwsh.
function Invoke-Rewritten([string]$Rewritten) {
    # `pwsh -Command` itself reports 1 for any failed last statement, so ask for the script's exit code explicitly.
    $out = & $pwsh -NoProfile -Command ($Rewritten + "`nexit `$LASTEXITCODE") 2>&1 | Out-String
    return [pscustomobject]@{ Exit = $LASTEXITCODE; Out = $out.TrimEnd() }
}

$pane = $null
try {
    $pane = & $session | ConvertFrom-Json
    Start-Sleep -Seconds 3
    Assert 'AI-SHELL pane created' ($pane.pane_id -gt 0)

    # 1. a command is rewritten, runs in the pane, output and exit code come back
    $h = Invoke-Hook 'Write-Output "hello from pane"; Get-Location | Select-Object -ExpandProperty Path' 'toolu_1'
    $upd = ($h.Out | ConvertFrom-Json).hookSpecificOutput.updatedInput
    Assert 'hook rewrites command' ($h.Exit -eq 0 -and $upd.command -like '*Invoke-InAiShell.ps1*') "exit=$($h.Exit) out=$($h.Out) err=$($h.Err)"
    Assert 'no permissionDecision emitted' ($h.Out -notlike '*permissionDecision*')
    $r = Invoke-Rewritten $upd.command
    Assert 'output returned' ($r.Out -like '*hello from pane*' -and $r.Out -like "*$repoRoot*") $r.Out
    Assert 'exit code 0' ($r.Exit -eq 0) "exit=$($r.Exit)"

    # 2. the command is visible in the pane
    $paneText = & $wez cli get-text --pane-id $pane.pane_id --start-line -200
    Assert 'command echoed in AI-SHELL pane' ((($paneText -join "`n") -match '\[AI [0-9a-f]{8}\]') -and (($paneText -join "`n") -match 'hello from pane'))

    # 3. non-zero exit code, multi-line, unicode, long line
    $h = Invoke-Hook "Write-Output 'tiếng Việt ✓'`ncmd /c exit 3" 'toolu_2'
    $r = Invoke-Rewritten (($h.Out | ConvertFrom-Json).hookSpecificOutput.updatedInput.command)
    Assert 'exit code propagated' ($r.Exit -eq 3) "exit=$($r.Exit) out=$($r.Out)"
    Assert 'unicode output' ($r.Out -like '*tiếng Việt ✓*') $r.Out
    $h = Invoke-Hook "Write-Output ('x' * 400)" 'toolu_3'
    $r = Invoke-Rewritten (($h.Out | ConvertFrom-Json).hookSpecificOutput.updatedInput.command)
    Assert 'long line returned intact (wrapped row joined)' ($r.Out -like ('*' + ('x' * 400) + '*')) ("len=" + $r.Out.Length)

    $paneText = (& $wez cli get-text --pane-id $pane.pane_id --start-line -200) -join "`n"
    Assert 'no stray continuation prompt in pane' ($paneText -notmatch '(?m)^>>')

    # 3b. a command that overruns the timeout is interrupted and reported (124); the pane stays usable
    $h = Invoke-Hook 'Start-Sleep -Seconds 60' 'toolu_t' @{ timeout = 5000 }
    $r = Invoke-Rewritten (($h.Out | ConvertFrom-Json).hookSpecificOutput.updatedInput.command)
    Assert 'timeout -> exit 124 with note' ($r.Exit -eq 124 -and $r.Out -like '*timed out*') "exit=$($r.Exit) out=$($r.Out)"
    Start-Sleep -Seconds 1
    $h = Invoke-Hook 'Write-Output after-timeout' 'toolu_t2'
    $r = Invoke-Rewritten (($h.Out | ConvertFrom-Json).hookSpecificOutput.updatedInput.command)
    Assert 'pane usable after timeout' ($r.Exit -eq 0 -and $r.Out -like '*after-timeout*') "exit=$($r.Exit) out=$($r.Out)"

    # 4. command id links command and result records in the audit log
    $recs = @(Get-Content (Get-ChildItem $env:AI_SHELL_AUDIT_DIR -Filter *.jsonl).FullName | ForEach-Object { $_ | ConvertFrom-Json })
    $cmd1 = $recs | Where-Object { $_.type -eq 'command' -and $_.tool_use_id -eq 'toolu_1' }
    $res1 = $recs | Where-Object { $_.type -eq 'result' -and $_.tool_use_id -eq 'toolu_1' }
    Assert 'command record routed with command_id' ($cmd1.routed -eq $true -and $cmd1.command_id)
    Assert 'result record shares command_id' ($res1.command_id -eq $cmd1.command_id -and $res1.exit_code -eq 0 -and $res1.output -like '*hello from pane*')

    # 5. background commands are not routed
    $h = Invoke-Hook 'Get-Date' 'toolu_4' @{ run_in_background = $true }
    Assert 'background command left alone' ($h.Exit -eq 0 -and $h.Out -notlike '*updatedInput*')

    # 6. pane closed -> next command is blocked with a reason (exit 2), not run elsewhere
    & $wez cli kill-pane --pane-id $pane.pane_id; Start-Sleep -Seconds 1
    $h = Invoke-Hook 'Get-Date' 'toolu_5'
    Assert 'closed pane -> exit 2' ($h.Exit -eq 2) "exit=$($h.Exit)"
    Assert 'closed pane -> reason on stderr' ($h.Err -like '*AI-SHELL pane not found*') $h.Err
    $recs = @(Get-Content (Get-ChildItem $env:AI_SHELL_AUDIT_DIR -Filter *.jsonl).FullName | ForEach-Object { $_ | ConvertFrom-Json })
    Assert 'blocked decision logged' (@($recs | Where-Object { $_.tool_use_id -eq 'toolu_5' -and $_.decision -eq 'blocked' }).Count -eq 1)
    $pane = $null
}
finally {
    if ($pane) { & $wez cli kill-pane --pane-id $pane.pane_id 2>$null }
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
if ($failures) { Write-Host "$failures failure(s)"; exit 1 }
Write-Host 'All tests passed'
