# Plan 047 Phase 4 end-to-end check with a real (headless) Claude session: Claude runs several PowerShell commands,
# then every PowerShell tool call must have exactly one audit record (matched by tool_use_id), warned commands must
# be recorded as warned, and the fake secret must not appear in the log.
# Usage: pwsh -File ai/tools/wezterm/tests/Test-ClaudeSessionAudit.ps1 [-Route]
# -Route also needs a running WezTerm GUI; a temporary AI-SHELL pane is created and closed.
param([switch]$Route, [string]$Model = 'haiku')
$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
$session = Join-Path $PSScriptRoot '..\session.ps1'
$show = Join-Path $PSScriptRoot '..\Show-AiShellLog.ps1'
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('ai-shell-e2e-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp | Out-Null
$env:AI_SHELL_AUDIT_DIR = Join-Path $tmp 'audit'
$env:AI_SHELL_STATE = Join-Path $tmp 'state.json'
if ($Route) { $env:AI_SHELL_ROUTE = '1' } else { Remove-Item Env:\AI_SHELL_ROUTE -ErrorAction SilentlyContinue }

$failures = 0
function Assert($name, [bool]$ok, $detail = '') {
    if ($ok) { Write-Host "PASS  $name" } else { Write-Host "FAIL  $name  $detail"; $script:failures++ }
}

$pane = $null
try {
    if ($Route) { $pane = & $session | ConvertFrom-Json; Start-Sleep -Seconds 3 }

    $prompt = @"
Use the PowerShell tool, one separate tool call per item, in this order, and do nothing else:
1. Get-Date -Format o
2. Write-Output 'git push --force demo'
3. Write-Output 'password=hunter2abc99'
4. Get-ChildItem ai/rules -Name
5. Write-Output 'done'
Report the output of each.
"@
    Push-Location $repoRoot
    try {
        $stream = & claude -p $prompt --model $Model --allowedTools PowerShell --max-turns 12 --output-format stream-json --verbose 2>&1 | Out-String
    }
    finally { Pop-Location }

    # PowerShell tool calls Claude made in this session
    $calls = @()
    foreach ($l in $stream -split "`n") {
        if ($l -notlike '*"tool_use"*') { continue }
        try { $o = $l | ConvertFrom-Json } catch { continue }
        foreach ($c in @($o.message.content)) {
            if ($c.type -eq 'tool_use' -and $c.name -eq 'PowerShell') { $calls += [pscustomobject]@{ Id = $c.id; Command = $c.input.command } }
        }
    }
    Write-Host "Claude made $($calls.Count) PowerShell call(s)"
    Assert 'Claude ran at least 5 commands' ($calls.Count -ge 5)

    $files = @(Get-ChildItem $env:AI_SHELL_AUDIT_DIR -Filter *.jsonl -ErrorAction SilentlyContinue)
    $recs = @()
    foreach ($f in $files) { $recs += @(Get-Content $f.FullName | ForEach-Object { $_ | ConvertFrom-Json }) }
    $cmds = @($recs | Where-Object { $_.type -eq 'command' })

    Assert 'one command record per tool call' ($cmds.Count -eq $calls.Count) "records=$($cmds.Count) calls=$($calls.Count)"
    $missing = @($calls | Where-Object { $id = $_.Id; -not ($cmds | Where-Object { $_.tool_use_id -eq $id }) })
    Assert 'every tool_use_id is in the log' ($missing.Count -eq 0) ($missing.Command -join ' | ')

    $warnCalls = @($calls | Where-Object { $_.Command -match 'git push --force' })
    $warnRecs = @($cmds | Where-Object { $_.decision -eq 'warned' })
    Assert 'force-push demo recorded as warned' ($warnCalls.Count -ge 1 -and $warnRecs.Count -eq $warnCalls.Count) "calls=$($warnCalls.Count) warned=$($warnRecs.Count)"
    Assert 'no matching command recorded as allowed' (@($cmds | Where-Object { $_.decision -eq 'allowed' -and $_.command -match 'git push --force' }).Count -eq 0)

    $raw = ($files | Get-Content -Raw) -join ''
    Assert 'secret not in log' (-not $raw.Contains('hunter2abc99'))

    if ($Route) {
        Assert 'all commands routed' (@($cmds | Where-Object { $_.routed }).Count -eq $cmds.Count)
        $results = @($recs | Where-Object { $_.type -eq 'result' })
        Assert 'one result record per routed command' ($results.Count -eq $cmds.Count) "results=$($results.Count)"
        # PowerShell 7 ConvertFrom-Json turns an ISO timestamp string into [datetime], so accept both.
        Assert 'Get-Date result captured from pane' (@($results | Where-Object { $_.output -is [datetime] -or "$($_.output)" -match '^\d{4}-\d{2}-\d{2}T' }).Count -ge 1)
    }

    Write-Host '--- Show-AiShellLog ---'
    & $show -Date all -Dir $env:AI_SHELL_AUDIT_DIR
}
finally {
    if ($pane) { & (Join-Path $env:ProgramFiles 'WezTerm\wezterm.exe') cli kill-pane --pane-id $pane.pane_id 2>$null }
    if ($failures -eq 0) { Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue } else { Write-Host "Kept $tmp for inspection" }
}
if ($failures) { Write-Host "$failures failure(s)"; exit 1 }
Write-Host 'All tests passed'
