# Test of ai/tools/Test-AgentConfigDrift.ps1 with stub registry, overlay and gateway files (plan 080). Calls no AI.
# Run only when asked (ai/rules/build-test.md):  pwsh -NoProfile -File ai/tools/tests/Test-AgentConfigDrift.ps1
$ErrorActionPreference = 'Stop'
$script = Join-Path $PSScriptRoot '..\Test-AgentConfigDrift.ps1'
$dir = Join-Path ([IO.Path]::GetTempPath()) ('drift-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$home1 = Join-Path $env:USERPROFILE '.codex-test-b'
try {
    function Save($name, $obj) { $obj | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $dir $name) -Encoding UTF8 }
    function Reg($t2 = 'model-x') { @{ agents = @{ codex = @{ tiers = @{ T1 = $null; T2 = $t2; T3 = $null; T4 = $null } } } } }
    function Local($extra = @{}) { @{ targets = (@{ 'codex-b' = @{ extends = 'codex'; env = @{ CODEX_HOME = $home1 } } } + $extra) } }
    function Gw($model = 'model-x', $aliasHome = '~/.codex-test-b', $base = 'codex', $name = 'codex-b') {
        @{ AiConnections = @{ codex = @{ Kind = 'Cli'; Cli = 'codex'; Model = $model }; $name = @{ Kind = 'Cli'; Cli = $name; Model = $model }; agy = @{ Kind = 'Cli'; Cli = 'agy' }; groq = @{ Kind = 'Http'; Model = 'other' } }
            Gateway = @{ CliAliases = @{ $name = @{ Base = $base; Env = @{ CODEX_HOME = $aliasHome } } } } }
    }
    function Run($reg, $loc, $gw) {
        Save 'reg.json' $reg; if ($gw) { Save 'gw.json' $gw } elseif (Test-Path "$dir\gw.json") { Remove-Item "$dir\gw.json" }
        if ($loc) { Save 'local.json' $loc } elseif (Test-Path "$dir\local.json") { Remove-Item "$dir\local.json" }
        $out = pwsh -NoProfile -File $script -RegistryPath "$dir\reg.json" -LocalRegistryPath "$dir\local.json" -GatewayConfig "$dir\gw.json" 2>&1
        [pscustomobject]@{ Exit = $LASTEXITCODE; Text = ($out -join "`n") }
    }
    $failures = 0
    function Check([string]$Name, [bool]$Ok, $Detail = '') { if ($Ok) { Write-Host "PASS  $Name" } else { Write-Host "FAIL  $Name  $Detail"; $script:failures++ } }

    $r = Run (Reg) (Local) (Gw)
    Check 'everything agrees: ok (tilde in the alias equals the full path in the overlay)' ($r.Exit -eq 0 -and $r.Text -match 'config drift: ok') $r.Text
    $r = Run (Reg) (Local) (Gw -model 'model-y')
    Check 'gateway model differs from the T2 model: drift' ($r.Exit -eq 1 -and $r.Text -match "uses 'model-y' but registry.json codex T2 is 'model-x'") $r.Text
    $r = Run (Reg) (Local) (Gw -aliasHome '~/.codex-other')
    Check 'CODEX_HOME differs: drift' ($r.Exit -eq 1 -and $r.Text -match 'CODEX_HOME') $r.Text
    $r = Run (Reg) (Local) (Gw -name 'codex-c')
    Check 'alias with no overlay target: drift' ($r.Exit -eq 1 -and $r.Text -match "alias 'codex-c' has no target") $r.Text
    $r = Run (Reg) (Local) (Gw -base 'claude')
    Check 'alias base differs from extends: drift' ($r.Exit -eq 1 -and $r.Text -match 'extends') $r.Text
    $r = Run (Reg) (Local @{ 'codex-d' = @{ extends = 'codex'; env = @{ CODEX_HOME = (Join-Path $env:USERPROFILE '.codex-test-d') } } }) (Gw)
    Check 'overlay codex target without a gateway alias: warning only' ($r.Exit -eq 0 -and $r.Text -match "warning: .*'codex-d'") $r.Text
    $r = Run (Reg) $null (Gw -model 'model-y')
    Check 'no overlay: accounts skipped but the model is still checked' ($r.Exit -eq 1 -and $r.Text -match 'account check skipped' -and $r.Text -match 'model-y') $r.Text
    $r = Run (Reg) (Local) $null
    Check 'no gateway config: skipped, ok' ($r.Exit -eq 0 -and $r.Text -match 'skipped') $r.Text
    $r = Run (Reg -t2 $null) (Local) (Gw -model 'model-y')
    Check 'registry without a T2 model: model check skipped' ($r.Exit -eq 0 -and $r.Text -match 'model check skipped') $r.Text
    $r = Run (Reg) (Local) (Gw)
    Check 'non-Codex connections (agy, http) are never compared' ($r.Exit -eq 0)
}
finally { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue }
if ($failures -gt 0) { Write-Host "$failures check(s) FAILED"; exit 1 }
Write-Host 'All checks passed'
