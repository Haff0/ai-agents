# Test of ai/tools/Get-AiUsageReport.ps1 with synthetic audit records of the three lanes (plan 080, Phase 4).
# Calls no AI. Run only when asked (ai/rules/build-test.md):  pwsh -NoProfile -File ai/tools/tests/Test-AiUsageReport.ps1
$ErrorActionPreference = 'Stop'
$script = Join-Path $PSScriptRoot '..\Get-AiUsageReport.ps1'
$dir = Join-Path ([IO.Path]::GetTempPath()) ('usage-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $dir | Out-Null
try {
    $now = Get-Date
    function Rec([string]$Target, [string]$Via, [bool]$Ok, [string]$Err, [bool]$Launched = $true, $Usage = $null, [int]$Ms = 1000, [int]$MinutesAgo = 5) {
        $r = [ordered]@{ type = 'cross-ai-call'; ts = $now.AddMinutes(-$MinutesAgo).ToString('o'); ai = 'claude'; target = $Target; launched = $Launched; depth = 0; ok = $Ok; error = $Err; durationMs = $Ms; usage = $Usage }
        if ($Via) { $r.via = $Via }
        $r | ConvertTo-Json -Compress -Depth 4
    }
    $lines = @(
        (Rec 'codex' '' $true $null $true @{ totalTokens = 100; costUsd = 0.01 }),          # ask-ai record: no via field
        (Rec 'codex' '' $false 'timeout'),
        (Rec 'codex' 'worker' $true $null),
        (Rec 'codex' 'worker' $false 'cli-exit-nonzero'),
        (Rec 'codex' 'gateway' $true $null $true @{ totalTokens = 40; costUsd = $null } 2000 30),
        (Rec 'codex-work' 'gateway' $false 'QuotaExhausted (HTTP 429)'),
        (Rec 'codex-work' 'gateway' $false 'QuotaExhausted (HTTP 429)'),
        (Rec 'codex-work' 'gateway' $false 'Overloaded (HTTP 503)'),
        (Rec 'gateway:codex-pool' 'gateway' $false 'policy-blocked' $false),                  # never reached a provider: not counted
        '{"type":"shell","ts":"x"}', 'not json')
    Set-Content -LiteralPath (Join-Path $dir ($now.ToString('yyyy-MM-dd') + '.jsonl')) -Value $lines
    Set-Content -LiteralPath (Join-Path $dir ($now.AddDays(-30).ToString('yyyy-MM-dd') + '.jsonl')) -Value (Rec 'old' 'gateway' $true $null)

    $rows = @(pwsh -NoProfile -File $script -AuditDir $dir -Days 7 -Json | ConvertFrom-Json)
    $failures = 0
    function Check([string]$Name, [bool]$Ok, $Detail = '') { if ($Ok) { Write-Host "PASS  $Name" } else { Write-Host "FAIL  $Name  $Detail"; $script:failures++ } }
    function Row([string]$t, [string]$v) { $rows | Where-Object { $_.target -eq $t -and $_.via -eq $v } }

    Check 'one row per target and lane: codex x3 lanes + codex-work gateway' ($rows.Count -eq 4) ($rows | ConvertTo-Json -Compress)
    $a = Row 'codex' 'ask-ai'
    Check 'record without via counts as ask-ai; tokens and cost kept' ($a.calls -eq 2 -and $a.failed -eq 1 -and $a.okPercent -eq 50 -and $a.tokens -eq 100 -and $a.costUsd -eq 0.01 -and $a.topError -eq 'timeout x1')
    $w = Row 'codex' 'worker'
    Check 'worker lane: calls and failures, no token numbers' ($w.calls -eq 2 -and $w.failed -eq 1 -and -not $w.tokens)
    $g = Row 'codex' 'gateway'
    Check 'gateway lane: ok call with a total but no cost' ($g.calls -eq 1 -and $g.failed -eq 0 -and $g.tokens -eq 40 -and $null -eq $g.costUsd -and $g.lastOk)
    $q = Row 'codex-work' 'gateway'
    Check 'quota errors surface per account as topError' ($q.calls -eq 3 -and $q.failed -eq 3 -and $q.topError -eq 'QuotaExhausted (HTTP 429) x2' -and -not $q.lastOk) ($q | ConvertTo-Json -Compress)
    Check 'not launched, other record types, bad lines and files outside the window are ignored' (-not ($rows | Where-Object { $_.target -in 'gateway:codex-pool', 'old' }))
    $one = @(pwsh -NoProfile -File $script -AuditDir $dir -Days 7 -Target codex-work -Json | ConvertFrom-Json)
    Check '-Target filters' ($one.Count -eq 1 -and $one[0].target -eq 'codex-work')
}
finally { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue }
if ($failures -gt 0) { Write-Host "$failures check(s) FAILED"; exit 1 }
Write-Host 'All checks passed'
