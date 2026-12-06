# One read-only check of the whole shared AI setup. Runs, in order:
#   1. Sync-SkillRedirects.ps1 -Check   (skill redirect stubs of every CLI)
#   2. Sync-Agents.ps1 -Check           (generated agent files of every CLI)
#   3. Test-KitPortability.ps1          (ai/ carries no project-specific content)
#   4. Test-AgentConfigDrift.ps1        (Codex accounts and model agree across registry, overlay and gateway config)
# Then warns, without failing, about a file that CLAUDE.md imports with `@` but that does not exist
# (such a file may be git-ignored and live on one machine only).
# Exit 0 when all four checks pass, 1 otherwise. Nothing is written.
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

Write-Host '== entry imports'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$entry = Join-Path $root 'CLAUDE.md'
$imports = @(if (Test-Path -LiteralPath $entry) {
        Get-Content -LiteralPath $entry | ForEach-Object { if ($_ -match '^@(\S+)\s*$') { $Matches[1] } }
    })
$missing = @($imports | Where-Object { -not (Test-Path -LiteralPath ([IO.Path]::Combine($root, ($_ -replace '^~(?=[/\\])', $HOME)))) })
foreach ($m in $missing) { Write-Host "warning: CLAUDE.md imports '$m', which does not exist" }
Write-Host "entry imports: $($imports.Count) found, $($missing.Count) missing"

# Size ceiling of the always-loaded context (CLAUDE.md plus its imports; plan 082). Raise it only on purpose.
$maxContextBytes = 14500
$contextFiles = @($entry) + @($imports | ForEach-Object { [IO.Path]::Combine($root, ($_ -replace '^~(?=[/\\])', $HOME)) })
$contextBytes = 0
foreach ($f in $contextFiles) { if (Test-Path -LiteralPath $f) { $contextBytes += (Get-Item -LiteralPath $f).Length } }
Write-Host "always-loaded context: $contextBytes bytes (ceiling $maxContextBytes)"
if ($contextBytes -gt $maxContextBytes) { $failed += 'context size' }

if ($failed.Count -gt 0) { Write-Host "ai setup: FAILED ($($failed -join ', '))"; exit 1 }
Write-Host 'ai setup: ok'
