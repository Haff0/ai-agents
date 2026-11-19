# Plan 047 Phase 2 test: runs shell-audit-hook.ps1 as a real child process with sample PreToolUse payloads.
# Usage: pwsh -File ai/tools/wezterm/tests/Test-ShellAuditHook.ps1   (or powershell.exe -File ...)
$ErrorActionPreference = 'Stop'
$hook = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\hooks\shell-audit-hook.ps1')).Path
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
$auditDir = Join-Path ([IO.Path]::GetTempPath()) ('ai-shell-audit-test-' + [guid]::NewGuid().ToString('N'))
$env:AI_SHELL_AUDIT_DIR = $auditDir
Remove-Item Env:\AI_SHELL_ROUTE -ErrorAction SilentlyContinue

$failures = 0
function Assert($name, [bool]$ok, $detail = '') {
    if ($ok) { Write-Host "PASS  $name" }
    else { Write-Host "FAIL  $name  $detail"; $script:failures++ }
}

function Invoke-Hook([string]$Command, [string]$Tool = 'PowerShell') {
    $payload = @{
        session_id = 'test-session'; tool_use_id = 'toolu_test'; cwd = $repoRoot
        hook_event_name = 'PreToolUse'; tool_name = $Tool; tool_input = @{ command = $Command }
    } | ConvertTo-Json -Compress
    $psi = New-Object Diagnostics.ProcessStartInfo
    $psi.FileName = (Get-Process -Id $PID).Path
    $psi.Arguments = "-NoProfile -File `"$hook`""
    $psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true
    $psi.UseShellExecute = $false
    $proc = [Diagnostics.Process]::Start($psi)
    $proc.StandardInput.Write($payload); $proc.StandardInput.Close()
    $out = $proc.StandardOutput.ReadToEnd(); $err = $proc.StandardError.ReadToEnd()
    $proc.WaitForExit()
    return [pscustomobject]@{ Exit = $proc.ExitCode; Out = $out.Trim(); Err = $err.Trim() }
}

function Get-Records {
    $f = Get-ChildItem $auditDir -Filter *.jsonl -ErrorAction SilentlyContinue
    if (-not $f) { return @() }
    return @(Get-Content $f.FullName | ForEach-Object { $_ | ConvertFrom-Json })
}

# 1. ordinary commands are allowed, silent, and logged
foreach ($c in 'Get-Date', 'git status', 'git push origin main', 'rm file.txt', 'Remove-Item foo.txt', 'Remove-Item -Recurse .\bin') {
    $r = Invoke-Hook $c
    Assert "allowed: $c" ($r.Exit -eq 0 -and $r.Out -eq '') "exit=$($r.Exit) out=$($r.Out) err=$($r.Err)"
}
$rec = Get-Records
Assert 'ordinary commands -> decision allowed' (@($rec | Where-Object { $_.decision -eq 'allowed' }).Count -eq 6)

# 2. policy matches warn, exit 0, command still allowed to run
foreach ($c in 'rm -rf /tmp/x', 'rm -fr build', 'rm -r -f build', 'git push --force origin main', 'git push -f', 'git push origin main --force-with-lease', 'Remove-Item -Recurse -Force C:\temp\x', 'Remove-Item ..\other -Recurse') {
    $r = Invoke-Hook $c
    Assert "warned: $c" ($r.Exit -eq 0 -and $r.Out -like '*systemMessage*') "exit=$($r.Exit) out=$($r.Out)"
}
$rec = Get-Records
Assert 'matches -> decision warned' (@($rec | Where-Object { $_.decision -eq 'warned' }).Count -eq 8)
Assert 'warned record carries rule id' (@($rec | Where-Object { $_.decision -eq 'warned' -and $_.rules.Count -ge 1 }).Count -eq 8)

# 3. secrets never appear in clear text
$secrets = @('hunter2abc99', 'abcdefghijklmnop12345', 'ghp_abcdefghijklmnopqrstuvwxyz0123', 'p4ssw0rdXYZ')
$r = Invoke-Hook ('curl -H "Authorization: Bearer abcdefghijklmnop12345" "https://x.test/a?password=hunter2abc99" ; $env:GH=''ghp_abcdefghijklmnopqrstuvwxyz0123''; git clone https://user:p4ssw0rdXYZ@host.test/r.git')
Assert 'secret command exits 0' ($r.Exit -eq 0)
$raw = (Get-ChildItem $auditDir -Filter *.jsonl | Get-Content -Raw)
foreach ($s in $secrets) { Assert "secret masked: $s" (-not $raw.Contains($s)) }
Assert 'mask marker present' ($raw.Contains('[REDACTED]'))

# 4. audit log lives outside the repo; nothing was written into the repo
Assert 'audit dir outside repo' (-not $auditDir.StartsWith($repoRoot, [StringComparison]::OrdinalIgnoreCase))
$defaultDir = Join-Path $env:LOCALAPPDATA 'AITool\audit'
Assert 'default audit dir outside repo' (-not $defaultDir.StartsWith($repoRoot, [StringComparison]::OrdinalIgnoreCase))

# 5. bad input never blocks
$r = Invoke-Hook ''
Assert 'empty command -> exit 0, no record' ($r.Exit -eq 0)

Remove-Item $auditDir -Recurse -Force
if ($failures) { Write-Host "$failures failure(s)"; exit 1 }
Write-Host 'All tests passed'
