# Test of ai/tools/Get-AgentRoute.ps1 with a stub registry, overlay and gateway config (plan 080, Phase 3).
# Calls no AI. Run only when asked (ai/rules/build-test.md):  pwsh -NoProfile -File ai/tools/tests/Test-AgentRoute.ps1
$ErrorActionPreference = 'Stop'
$script = Join-Path $PSScriptRoot '..\Get-AgentRoute.ps1'
$dir = Join-Path ([IO.Path]::GetTempPath()) ('route-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $dir | Out-Null
try {
    @{ agents = @{ codex = @{}; claude = @{}; agy = @{} } } | ConvertTo-Json -Depth 5 | Set-Content "$dir\registry.json"
    @{ targets = @{ 'codex-b' = @{ extends = 'codex' } }
        routes = @{ implement = @('codex', 'codex-b', 'ghost'); review = @('agy', 'codex'); 'read-large' = @('codex'); deep = @('claude') }
    } | ConvertTo-Json -Depth 5 | Set-Content "$dir\local.json"
    @{ Gateway = @{
            Combos = @{
                pool = @{ Steps = @(@{ Connection = 'codex' }, @{ Connection = 'agy' }) }
                free = @{ Steps = @(@{ Connection = 'codex' }, @{ Connection = 'groq' }) }
                keyless = @{ Steps = @(@{ Connection = 'groq' }) }
            }
            Policy = @{ Connections = @{ codex = @{ MaxSensitivity = 'Internal' }; agy = @{ MaxSensitivity = 'Internal' }; groq = @{ MaxSensitivity = 'Public' } } }
        }
    } | ConvertTo-Json -Depth 8 | Set-Content "$dir\gw.json"

    function Route([string]$Kind, [string]$Tier, [string]$Sens, [switch]$NoLocal) {
        $a = @('-NoProfile', '-File', $script, '-Kind', $Kind, '-Tier', $Tier, '-Sensitivity', $Sens, '-RegistryPath', "$dir\registry.json", '-GatewayConfig', "$dir\gw.json",
            '-LocalRegistryPath', $(if ($NoLocal) { "$dir\missing.json" } else { "$dir\local.json" }))
        pwsh @a | ConvertFrom-Json
    }
    $failures = 0
    function Check([string]$Name, [bool]$Ok, $Detail = '') { if ($Ok) { Write-Host "PASS  $Name" } else { Write-Host "FAIL  $Name  $Detail"; $script:failures++ } }
    function Same($a, $b) { (@($a) -join ',') -eq (@($b) -join ',') }

    $r = Route implement T2 internal
    Check 'implement T2 internal: worker, route order, unknown target dropped and reported' ($r.lane -eq 'worker' -and (Same $r.targets 'codex,codex-b') -and ($r.warnings -join ' ') -match 'ghost') ($r | ConvertTo-Json -Compress)
    Check 'implement never lists gateway combos' ($r.gatewayCombos.Count -eq 0)
    Check 'implement T3: stays in the session' ((Route implement T3 internal).lane -eq 'self')
    Check 'implement T4 public: stays in the session' ((Route implement T4 public).lane -eq 'self')
    $r = Route implement T1 secret
    Check 'secret: never delegated, no targets, no combos' ($r.lane -eq 'self' -and $r.targets.Count -eq 0 -and $r.gatewayCombos.Count -eq 0)
    Check 'review secret: also stays' ((Route review T2 secret).lane -eq 'self')
    $r = Route review T2 internal
    Check 'review internal: ask-ai, route order, only combos whose every step allows internal' ($r.lane -eq 'ask-ai' -and (Same $r.targets 'agy,codex') -and (Same $r.gatewayCombos 'pool')) ($r | ConvertTo-Json -Compress)
    $r = Route review T2 public
    Check 'review public: free providers join the allowed combos' ((@($r.gatewayCombos) | Sort-Object) -join ',' -eq 'free,keyless,pool') ($r.gatewayCombos -join ',')
    $r = Route deep T4 internal
    Check 'deep: ask-ai with claude, no gateway combos' ($r.lane -eq 'ask-ai' -and (Same $r.targets 'claude') -and $r.gatewayCombos.Count -eq 0)
    $r = Route implement T2 internal -NoLocal
    Check 'no overlay: falls back to the base codex target and says so' ($r.lane -eq 'worker' -and (Same $r.targets 'codex') -and ($r.warnings -join ' ') -match 'registry.local.json')
    $r = Route review T2 internal -NoLocal
    Check 'no overlay, review: no target, stays in the session' ($r.lane -eq 'self' -and $r.targets.Count -eq 0)
}
finally { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue }
if ($failures -gt 0) { Write-Host "$failures check(s) FAILED"; exit 1 }
Write-Host 'All checks passed'
