# Checks that the places that name the same Codex accounts and model agree (plan 080: one source, no drift). Read-only.
#
#   pwsh -NoProfile -File ai/tools/Test-AgentConfigDrift.ps1 [-RegistryPath ..] [-LocalRegistryPath ..] [-GatewayConfig ..]
#
# Sources compared:
#   ai/agents/registry.json         agents.codex.tiers.T2, the model Invoke-AiWorker.ps1 uses by default
#   ai/agents/registry.local.json   this machine's accounts (targets that extend codex, with their CODEX_HOME)
#   gateway config                  ai/tools/agent-gateway/gateway.json, else gateway.example.json (optional pack `gateway`):
#                                   AiConnections.<name>.Model of every Codex connection, Gateway.CliAliases.<name> (Base, Env.CODEX_HOME)
# Failures (exit 1): a Codex connection whose Model differs from the T2 model; a gateway alias with no target of the same
#   name in registry.local.json, or with another base CLI, or another CODEX_HOME ("~" means the user profile).
# Warnings (exit 0): a codex-family target of the overlay that the gateway has no alias for.
# Skipped, not failed: a file that does not exist (a machine without the overlay or without the gateway pack).
[CmdletBinding()]
param(
    [string]$RegistryPath,
    [string]$LocalRegistryPath,
    [string]$GatewayConfig
)
$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (-not $RegistryPath) { $RegistryPath = Join-Path $repoRoot 'ai\agents\registry.json' }
if (-not $LocalRegistryPath) { $LocalRegistryPath = Join-Path $repoRoot 'ai\agents\registry.local.json' }
if (-not $GatewayConfig) {
    $dir = Join-Path $PSScriptRoot 'agent-gateway'
    $GatewayConfig = @('gateway.json', 'gateway.example.json' | ForEach-Object { Join-Path $dir $_ } | Where-Object { Test-Path -LiteralPath $_ }) | Select-Object -First 1
}

function Read-Json([string]$path) { if ($path -and (Test-Path -LiteralPath $path)) { Get-Content -Raw -Encoding UTF8 -LiteralPath $path | ConvertFrom-Json } else { $null } }
function Get-Prop($obj, [string]$name) { if ($obj -and $obj.PSObject.Properties[$name]) { $obj.$name } else { $null } }
function Resolve-Home([string]$p) {
    if (-not $p) { return $null }
    $x = $p -replace '/', '\'
    if ($x -eq '~' -or $x.StartsWith('~\')) { $x = $env:USERPROFILE + $x.Substring(1) }
    try { $x = [IO.Path]::GetFullPath($x) } catch { }
    $x.TrimEnd('\').ToLowerInvariant()
}

$failures = [System.Collections.Generic.List[string]]::new()
$warnings = [System.Collections.Generic.List[string]]::new()
$notes = [System.Collections.Generic.List[string]]::new()

$registry = Read-Json $RegistryPath
$local = Read-Json $LocalRegistryPath
$gw = Read-Json $GatewayConfig
if (-not $registry) { Write-Host "config drift: registry.json not found ($RegistryPath), skipped"; exit 0 }
if (-not $gw) { Write-Host 'config drift: no gateway config (pack gateway not installed), skipped'; exit 0 }
$notes.Add("gateway config: $GatewayConfig")

$t2 = Get-Prop (Get-Prop (Get-Prop $registry.agents 'codex') 'tiers') 'T2'
$aliases = Get-Prop $gw.Gateway 'CliAliases'

# Which CLI names are Codex: the base CLI and every gateway alias whose Base is codex.
$codexNames = @('codex')
if ($aliases) { foreach ($a in $aliases.PSObject.Properties) { if ((Get-Prop $a.Value 'Base') -eq 'codex') { $codexNames += $a.Name } } }

# 1. Models.
if (-not $t2) { $notes.Add('registry.json has no codex T2 model: model check skipped') }
else {
    foreach ($c in (Get-Prop $gw 'AiConnections').PSObject.Properties) {
        if ((Get-Prop $c.Value 'Kind') -ne 'Cli' -or (Get-Prop $c.Value 'Cli') -notin $codexNames) { continue }
        $m = Get-Prop $c.Value 'Model'
        if ($m -and $m -ne $t2) { $failures.Add("model: gateway connection '$($c.Name)' uses '$m' but registry.json codex T2 is '$t2'") }
    }
}

# 2. Accounts.
if (-not $local) { $notes.Add('no registry.local.json: account check skipped') }
else {
    $targets = Get-Prop $local 'targets'
    if ($aliases) {
        foreach ($a in $aliases.PSObject.Properties) {
            $t = Get-Prop $targets $a.Name
            if (-not $t) { $failures.Add("account: gateway alias '$($a.Name)' has no target of that name in registry.local.json"); continue }
            if ((Get-Prop $t 'extends') -ne (Get-Prop $a.Value 'Base')) { $failures.Add("account: '$($a.Name)' extends '$(Get-Prop $t 'extends')' in registry.local.json but the gateway alias Base is '$(Get-Prop $a.Value 'Base')'") }
            $homeLocal = Resolve-Home (Get-Prop (Get-Prop $t 'env') 'CODEX_HOME')
            $homeGw = Resolve-Home (Get-Prop (Get-Prop $a.Value 'Env') 'CODEX_HOME')
            if ($homeLocal -ne $homeGw) { $failures.Add("account: '$($a.Name)' CODEX_HOME is '$homeLocal' in registry.local.json but '$homeGw' in the gateway alias") }
        }
    }
    if ($targets) {
        foreach ($t in $targets.PSObject.Properties) {
            if ((Get-Prop $t.Value 'extends') -eq 'codex' -and -not ($aliases -and $aliases.PSObject.Properties[$t.Name])) {
                $warnings.Add("account: registry.local.json target '$($t.Name)' (codex) has no gateway alias; the gateway will not use it")
            }
        }
    }
}

foreach ($n in $notes) { Write-Host "  note: $n" }
foreach ($w in $warnings) { Write-Host "  warning: $w" }
foreach ($f in $failures) { Write-Host "  DRIFT: $f" }
if ($failures.Count -gt 0) { Write-Host "config drift: FAILED ($($failures.Count))"; exit 1 }
Write-Host 'config drift: ok'
