# One read-only check of the whole shared AI setup. Runs, in order:
#   1. Sync-SkillRedirects.ps1 -Check   (skill redirect stubs of every CLI)
#   2. Sync-Agents.ps1 -Check           (generated agent files of every CLI)
#   3. Test-KitPortability.ps1          (ai/ carries no project-specific content)
#   4. Test-AgentConfigDrift.ps1        (Codex accounts and model agree across registry, overlay and gateway config)
# Exit 0 when all four pass, 1 otherwise. Nothing is written.
#   pwsh ai/tools/Test-AiSetup.ps1
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'

$checks = @(
    @{ Name = 'skill redirects'; Script = 'Sync-SkillRedirects.ps1'; Args = @('-Check') }
    @{ Name = 'agents'; Script = 'Sync-Agents.ps1'; Args = @('-Check') }
    @{ Name = 'portability'; Script = 'Test-KitPortability.ps1'; Args = @() }
    @{ Name = 'config drift'; Script = 'Test-AgentConfigDrift.ps1'; Args = @() }
)

$failed = @()
foreach ($c in $checks) {
    Write-Host "== $($c.Name)"
    & pwsh -NoProfile -File (Join-Path $PSScriptRoot $c.Script) @($c.Args)
    if ($LASTEXITCODE -ne 0) { $failed += $c.Name }
}

if ($failed.Count -gt 0) { Write-Host "ai setup: FAILED ($($failed -join ', '))"; exit 1 }
Write-Host 'ai setup: ok'
