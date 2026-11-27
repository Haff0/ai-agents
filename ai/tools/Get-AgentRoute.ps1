# Which lane and which targets for a piece of work, given its kind, difficulty tier and data sensitivity. Prints one
# JSON object and calls nothing: no provider, no CLI. Plan 080, Phase 3. It applies the table in ai/rules/agent-usage.md
# ("Chọn đường theo độ khó và mức dữ liệu") so the orchestrator does not decide it from memory.
#
#   pwsh -NoProfile -File ai/tools/Get-AgentRoute.ps1 -Kind implement|review|read-large|deep [-Tier T1..T4] [-Sensitivity public|internal|secret]
#
# Lanes in the answer:
#   self     the interactive session does it (secret data, or a T3/T4 implementation, or an unknown route);
#   worker   Invoke-AiWorker.ps1 / Invoke-AiWorkerBatch.ps1, one worktree per worker, the only lane that writes files;
#   ask-ai   ai/tools/ask-ai.ps1, one read-only question, prompt masked and logged;
#   gateway  the agent gateway, several read-only text jobs at once (code goes into the brief; see agent-usage.md).
# Targets come from `routes.<kind>` in ai/agents/registry.local.json (this machine's overlay). A target that is neither
# in ai/agents/registry.json nor in the overlay is reported in `warnings` and dropped. `gatewayCombos` lists the combos
# whose EVERY step may see data of this sensitivity (Policy.Connections.<name>.MaxSensitivity of the gateway config,
# ai/tools/agent-gateway/gateway.json, else gateway.example.json). Free providers accept only Public data.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('implement', 'review', 'read-large', 'deep')][string]$Kind,
    [ValidateSet('T1', 'T2', 'T3', 'T4')][string]$Tier = 'T2',
    [ValidateSet('public', 'internal', 'secret')][string]$Sensitivity = 'internal',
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
$rank = @{ public = 0; internal = 1; secret = 2 }
$warnings = [System.Collections.Generic.List[string]]::new()
$reasons = [System.Collections.Generic.List[string]]::new()

function Read-Json([string]$path) { if ($path -and (Test-Path -LiteralPath $path)) { Get-Content -Raw -Encoding UTF8 -LiteralPath $path | ConvertFrom-Json } else { $null } }
$registry = Read-Json $RegistryPath
$local = Read-Json $LocalRegistryPath
if (-not $registry) { throw "registry not found: $RegistryPath" }
if (-not $local) { $warnings.Add("no registry.local.json at ${LocalRegistryPath}: only the built-in targets are known and no routes are defined") }

$known = @($registry.agents.PSObject.Properties.Name)
if ($local -and $local.targets) { $known += @($local.targets.PSObject.Properties.Name) }

# Gateway combos whose every step may carry this sensitivity.
$combos = @()
$gw = Read-Json $GatewayConfig
if ($gw -and $gw.Gateway.Combos) {
    foreach ($c in $gw.Gateway.Combos.PSObject.Properties) {
        $steps = @($c.Value.Steps)
        if ($steps.Count -eq 0) { continue }
        $allowed = $true
        foreach ($s in $steps) {
            $max = [string]$gw.Gateway.Policy.Connections.($s.Connection).MaxSensitivity
            if (-not $max -or -not $rank.ContainsKey($max.ToLowerInvariant()) -or $rank[$max.ToLowerInvariant()] -lt $rank[$Sensitivity]) { $allowed = $false; break }
        }
        if ($allowed) { $combos += $c.Name }
    }
}
elseif (-not $gw) { $warnings.Add('no gateway config found: gatewayCombos is empty') }

function Get-RouteTargets([string]$name) {
    $list = @()
    if ($local -and $local.routes -and $local.routes.PSObject.Properties[$name]) { $list = @($local.routes.$name) }
    elseif ($name -eq 'implement') {
        # No explicit route: the codex family (the base CLI plus overlay accounts that extend it) is the writer pool.
        $list = @('codex') + @(if ($local -and $local.targets) { $local.targets.PSObject.Properties | Where-Object { $_.Value.extends -eq 'codex' } | ForEach-Object { $_.Name } })
        $warnings.Add("no routes.implement in registry.local.json: using the codex family ($($list -join ', '))")
    }
    else { $warnings.Add("no routes.$name in registry.local.json") }
    $ok = @(); foreach ($t in $list) { if ($t -in $known) { $ok += $t } else { $warnings.Add("route target '$t' is not in registry.json or registry.local.json: dropped") } }
    $ok
}

$lane = 'self'; $targets = @(); $useCombos = @()
if ($Sensitivity -eq 'secret') {
    $reasons.Add('secret data never leaves the session: no worker, no ask-ai, no gateway')
    $combos = @()
}
elseif ($Kind -eq 'implement') {
    if ($Tier -in 'T3', 'T4') { $reasons.Add("$Tier work (design, integration, migration, security) stays in the interactive session; delegate only the T1/T2 parts of it") }
    else {
        $lane = 'worker'; $targets = @(Get-RouteTargets 'implement')
        $reasons.Add('writers run only through Invoke-AiWorker(.Batch).ps1, one worktree each; review the diff with another AI before merging')
        if ($targets.Count -eq 0) { $lane = 'self'; $reasons.Add('no writer target is available') }
    }
}
else {
    $targets = @(Get-RouteTargets $Kind)
    if ($Kind -eq 'deep' -or $Tier -eq 'T4') { $reasons.Add('a deep or T4 question wants the strongest model: ask once, read-only, and judge the answer yourself') }
    if ($targets.Count -gt 0) { $lane = 'ask-ai' } else { $reasons.Add("no target for $Kind") }
    if ($combos.Count -gt 0 -and $Kind -ne 'deep') {
        $useCombos = $combos
        $reasons.Add("several independent questions at once can use the gateway (text only, put the code in the brief, MaxPromptChars 20000): combos $($combos -join ', ')")
    }
    if ($Sensitivity -eq 'internal') { $reasons.Add('internal data (code, tickets): free providers are excluded by the gateway policy, not by this script alone') }
}
if ($Kind -eq 'implement') { $useCombos = @() }

[Console]::Out.WriteLine(([ordered]@{
            kind = $Kind; tier = $Tier; sensitivity = $Sensitivity; lane = $lane
            targets = $targets; gatewayCombos = $useCombos; reasons = @($reasons); warnings = @($warnings)
        } | ConvertTo-Json -Compress -Depth 4))
