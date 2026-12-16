# Read-only check that the portable core of ai/ carries no project-specific content, so the folder can be copied
# to another project by editing ai/project.json only.
#   pwsh ai/tools/Test-KitPortability.ps1                 # report; exit 1 when a finding is not in the baseline
#   pwsh ai/tools/Test-KitPortability.ps1 -ShowBaselined  # also list findings hidden by the baseline
# Scanned: every text file under ai/ that Git does not ignore, except ai/project.json, ai/kit.json, this script, the baseline file, the install state file, the one-off
# Migrate-AiKitState.ps1 (it names the legacy folder on purpose), and the
# paths listed under packs in ai/kit.json (personal files may be machine-specific on purpose).
# Finds: the project name and repo names from project.json, strings in kit.json "forbidden", absolute machine paths,
# and the literal docs dir from project.json (core must say <docs-dir> or read project.json instead;
# the docsExamples paths in kit.json are exempt from that one rule).
# ai/tools/portability-baseline.txt holds "path" lines for files whose findings are known and scheduled to be fixed;
# delete a line once its file is clean. The baseline must only shrink.
[CmdletBinding()]
param([switch]$ShowBaselined)
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'git/lib/GitGateway.ps1')
$root = ([string](Invoke-GatedGit -Root $PSScriptRoot -GitArgs 'rev-parse', '--show-toplevel')).Trim()
$aiDir = Join-Path $root 'ai'
$project = Get-Content -Raw -LiteralPath (Join-Path $aiDir 'project.json') | ConvertFrom-Json
$kit = Get-Content -Raw -LiteralPath (Join-Path $aiDir 'kit.json') | ConvertFrom-Json

$baselinePath = Join-Path $PSScriptRoot 'portability-baseline.txt'
$baseline = @{}
if (Test-Path -LiteralPath $baselinePath) {
    foreach ($line in Get-Content -LiteralPath $baselinePath) {
        $t = $line.Trim()
        if ($t -and -not $t.StartsWith('#')) { $baseline[$t] = $true }
    }
}

$rules = [System.Collections.Generic.List[object]]::new()
function Add-Rule([string]$Name, [string]$Pattern) { $rules.Add([pscustomobject]@{ Name = $Name; Regex = [regex]::new($Pattern) }) }
Add-Rule 'project name' ([regex]::Escape($project.project))
foreach ($r in $project.repos) { Add-Rule "repo name '$r'" ('\b' + [regex]::Escape($r) + '\b') }
foreach ($f in $kit.forbidden) { Add-Rule "forbidden '$f'" ([regex]::Escape($f)) }
Add-Rule 'machine path' '[A-Za-z]:[\\/]+Users[\\/]|/[a-z]/Users/|source[\\/]repos'
Add-Rule "hard-coded docs dir '$($project.paths.docsDir)'" ('(?<![\w.-])' + [regex]::Escape($project.paths.docsDir) + '[\\/]')

$skipFiles = @('ai/project.json', 'ai/kit.json', 'ai/tools/Test-KitPortability.ps1', 'ai/tools/portability-baseline.txt', 'ai/tools/Migrate-AiKitState.ps1', 'ai/.kit-install.json', 'ai/agents/registry.local.json')   # last one: git-ignored file of this machine
$docsExamples = @($kit.docsExamples | Where-Object { $_ })
$skipPrefixes = @($kit.packs.PSObject.Properties | ForEach-Object { $_.Value } | ForEach-Object { $_.TrimEnd('/') })
$textExt = '.md', '.ps1', '.py', '.json', '.lua', '.cs', '.txt', '.yml', '.yaml', '.mdc', ''

$new = 0; $known = 0
# Only files Git would publish: tracked plus untracked-but-not-ignored. Local git-ignored folders (a Python venv,
# build output, machine-only config) are not kit source and stay out of the scan.
$listed = @(Invoke-GatedGit -Root $root -GitArgs 'ls-files', '--cached', '--others', '--exclude-standard', '--', 'ai')
if ($LASTEXITCODE -ne 0) { throw "git ls-files failed: $listed" }
$kitFiles = @($listed | ForEach-Object { Join-Path $root ([string]$_).Trim() } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | ForEach-Object { Get-Item -LiteralPath $_ })
foreach ($file in $kitFiles) {
    if ($textExt -notcontains $file.Extension.ToLowerInvariant()) { continue }
    $rel = $file.FullName.Substring($root.Length + 1) -replace '\\', '/'
    # Build output and installed packages are not kit source (for example the runs dashboard's web/node_modules).
    if ($rel -match '/(node_modules|bin|obj|dist)/') { continue }
    if ($skipFiles -contains $rel) { continue }
    if ($skipPrefixes | Where-Object { $rel -eq $_ -or $rel.StartsWith($_ + '/') }) { continue }
    $isKnown = $baseline.ContainsKey($rel)
    $lineNo = 0
    foreach ($line in Get-Content -LiteralPath $file.FullName) {
        $lineNo++
        foreach ($rule in $rules) {
            if (-not $rule.Regex.IsMatch($line)) { continue }
            if ($rule.Name -like 'hard-coded docs dir*' -and ($docsExamples | Where-Object { $rel.StartsWith($_ + '/') })) { continue }
            if ($isKnown) { $known++ } else { $new++ }
            if (-not $isKnown -or $ShowBaselined) {
                $snippet = $line.Trim(); if ($snippet.Length -gt 110) { $snippet = $snippet.Substring(0, 110) + '...' }
                '{0}{1}:{2}  [{3}]  {4}' -f $(if ($isKnown) { '(baselined) ' } else { '' }), $rel, $lineNo, $rule.Name, $snippet
            }
        }
    }
}

"portability: $new new finding(s), $known baselined"
if ($new -gt 0) { exit 1 }
