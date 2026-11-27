# Seeds or refreshes the ai/ folder of the standalone ai-kit repo from this repository's tracked ai/ files.
#   pwsh ai-project/tools/Export-AiKit.ps1 -KitDir <ai-kit-path>
# Only the <KitDir>\ai folder is replaced; Install-AiKit.ps1, templates, tests and docs of the kit are not touched.
# Left out or rewritten on the way (they carry this project's data):
#   ai/project.json                       not shipped; Install-AiKit.ps1 creates one per project
#   ai/tools/portability-baseline.txt     shipped empty
#   ai/agents/registry.json               evidence paths and the project path in the description removed
# Once ai/.kit-install.json exists here the kit is the source of truth and this script refuses to run (use -AllowOverwrite to reseed on purpose).
[CmdletBinding()]
param([Parameter(Mandatory)][string]$KitDir, [switch]$AllowOverwrite)
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot '../../ai/tools/git/lib/GitGateway.ps1')
$root = ([string](Invoke-GatedGit -Root $PSScriptRoot -GitArgs 'rev-parse', '--show-toplevel')).Trim()
if ((Test-Path -LiteralPath (Join-Path $root 'ai/.kit-install.json')) -and -not $AllowOverwrite) {
    throw 'This repository consumes the ai-kit (ai/.kit-install.json exists): change the kit, then run Install-AiKit.ps1 here. Exporting would overwrite newer kit work; pass -AllowOverwrite only to reseed on purpose.'
}
$KitDir = (Resolve-Path -LiteralPath $KitDir).Path
if (-not (Test-Path -LiteralPath (Join-Path $KitDir 'Install-AiKit.ps1'))) { throw "'$KitDir' does not look like the ai-kit repo (no Install-AiKit.ps1)." }
if ($KitDir -eq $root) { throw 'KitDir must not be this repository.' }

$kitAi = Join-Path $KitDir 'ai'
if (Test-Path -LiteralPath $kitAi) { Remove-Item -LiteralPath $kitAi -Recurse -Force }

$skip = @('ai/project.json', 'ai/.kit-install.json')
$files = Invoke-GatedGit -Root $root -GitArgs 'ls-files', '-z', '--', 'ai' | ForEach-Object { $_ -split "`0" } | Where-Object { $_ }
$count = 0
foreach ($rel in $files) {
    if ($skip -contains $rel) { continue }
    $src = Join-Path $root ($rel -replace '/', '\')
    if (-not (Test-Path -LiteralPath $src -PathType Leaf)) { continue }   # tracked but deleted in the working tree
    $dest = Join-Path $KitDir ($rel -replace '/', '\')
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dest) | Out-Null
    Copy-Item -LiteralPath $src -Destination $dest
    $count++
}

# Project data out of the shipped copies.
$utf8 = New-Object Text.UTF8Encoding($false)
[IO.File]::WriteAllText((Join-Path $KitDir 'ai\tools\portability-baseline.txt'), "# Files whose Test-KitPortability.ps1 findings are known and scheduled to be fixed. Only ever remove lines.`n", $utf8)

$registryPath = Join-Path $KitDir 'ai\agents\registry.json'
if (Test-Path -LiteralPath $registryPath) {
    $registry = [IO.File]::ReadAllText($registryPath, $utf8) | ConvertFrom-Json
    function Clear-Evidence($node) {
        if ($node -is [System.Management.Automation.PSCustomObject]) {
            foreach ($p in $node.PSObject.Properties) {
                if ($p.Name -eq 'evidence') { $p.Value = $null } else { Clear-Evidence $p.Value }
            }
        } elseif ($node -is [System.Collections.IEnumerable] -and $node -isnot [string]) {
            foreach ($item in $node) { Clear-Evidence $item }
        }
    }
    Clear-Evidence $registry
    if ($registry.description) { $registry.description = [regex]::Replace([string]$registry.description, '\s*\([^)]*/[^)]*\)', '') }
    [IO.File]::WriteAllText($registryPath, (($registry | ConvertTo-Json -Depth 20) + "`n"), $utf8)
}

"exported $count file(s) to $kitAi"
