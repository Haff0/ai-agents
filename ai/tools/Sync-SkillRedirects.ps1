# Regenerates the redirect skills (.claude/.agents/.github/.opencode) from the canonical skills:
#   ai/skills/*/SKILL.md           shared skills, usable in any project
#   <projectSkillsDir>/*/SKILL.md  skills of this project only (projectSkillsDir in ai/project.json, optional)
# Each redirect keeps the canonical frontmatter (so tool discovery sees the same description) and links back.
# Run after adding a skill or changing a frontmatter:  pwsh ai/tools/Sync-SkillRedirects.ps1
# Use -Check to only report redirects that are missing or out of date (exit 1 when any is).
param([switch]$Check)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$utf8 = New-Object Text.UTF8Encoding($false)
$tools = '.claude', '.agents', '.github', '.opencode'
$stale = 0

$sources = @('ai/skills')
$configPath = Join-Path $root 'ai\project.json'
if (Test-Path -LiteralPath $configPath) {
    $config = [IO.File]::ReadAllText($configPath, $utf8) | ConvertFrom-Json
    if ($config.projectSkillsDir) { $sources += [string]$config.projectSkillsDir }
}

foreach ($source in $sources) {
    $sourceDir = Join-Path $root ($source -replace '/', '\')
    if (-not (Test-Path -LiteralPath $sourceDir)) { continue }
    foreach ($dir in Get-ChildItem $sourceDir -Directory) {
        $name = $dir.Name
        $canonical = Join-Path $dir.FullName 'SKILL.md'
        if (-not (Test-Path -LiteralPath $canonical)) { continue }
        $text = [IO.File]::ReadAllText($canonical, $utf8) -replace "`r`n", "`n"
        $m = [regex]::Match($text, '(?s)^---\n(.*?)\n---\n')
        if (-not $m.Success) { throw "No frontmatter in $canonical" }
        $link = "../../../$source/$name/SKILL.md"
        $body = "`n# Redirect`n`nThis skill is centralized at [$link]($link).`n`n**Always read and follow the canonical file in ``$source/``.** This redirect exists for tool discovery compatibility.`n"
        $expected = "---`n$($m.Groups[1].Value)`n---`n$body"

        foreach ($tool in $tools) {
            $target = Join-Path $root "$tool\skills\$name\SKILL.md"
            $current = if (Test-Path -LiteralPath $target) { [IO.File]::ReadAllText($target, $utf8) -replace "`r`n", "`n" } else { $null }
            if ($current -eq $expected) { continue }
            $stale++
            if ($Check) { Write-Output "stale: $tool/skills/$name/SKILL.md"; continue }
            New-Item -ItemType Directory -Force -Path (Split-Path $target) | Out-Null
            [IO.File]::WriteAllText($target, $expected, $utf8)
            Write-Output "updated: $tool/skills/$name/SKILL.md"
        }
    }
}

if ($Check -and $stale) { exit 1 }
Write-Output "redirects ok ($stale changed)"
