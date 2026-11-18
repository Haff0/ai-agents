# Summary of today's AI shell audit: counts per decision, then the last commands that were warned or blocked.
$dirName = if ($env:AI_SHELL_AUDIT_DIR) { $env:AI_SHELL_AUDIT_DIR } else { Join-Path $env:LOCALAPPDATA 'AiKit\audit' }
$f = Join-Path $dirName ((Get-Date -Format 'yyyy-MM-dd') + '.jsonl')
if (-not (Test-Path -LiteralPath $f)) { 'No AI commands recorded today.'; return }
$recs = @(Get-Content -LiteralPath $f | ForEach-Object { try { $_ | ConvertFrom-Json } catch { } } | Where-Object { $_.type -eq 'command' })
'Today: {0} AI commands' -f $recs.Count
foreach ($d in 'allowed', 'warned', 'blocked') {
    '  {0,-8} {1}' -f $d, @($recs | Where-Object { $_.decision -eq $d }).Count
}
$bad = @($recs | Where-Object { $_.decision -ne 'allowed' })
''
if (-not $bad) { 'No warned or blocked commands.'; return }
'Last warned / blocked:'
foreach ($r in ($bad | Select-Object -Last 8)) {
    $cmd = ($r.command -replace '\s+', ' ').Trim(); if ($cmd.Length -gt 140) { $cmd = $cmd.Substring(0, 140) + '...' }
    '{0:HH:mm} {1,-7} {2}' -f ([datetime]$r.ts), $r.decision, $cmd
}

