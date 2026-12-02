# Synchronizes per-CLI skill copies (.claude/.agents/.github/.opencode) directly from the canonical skills:
#   ai/skills/*/SKILL.md           shared skills, usable in any project
#   <projectSkillsDir>/*/SKILL.md  skills of this project only (projectSkillsDir in ai/project.json, optional)
# Full canonical content is synced (no extra redirect hop at runtime) with relative Markdown links rewritten so
# every link resolves from the generated location. Edit only the canonical file, then re-run this script.
# Run:    pwsh -NoProfile -File ai/tools/Sync-SkillRedirects.ps1
# Check:  pwsh -NoProfile -File ai/tools/Sync-SkillRedirects.ps1 -Check  (exit 1 when any copy is missing or stale)
param([switch]$Check)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$utf8 = New-Object Text.UTF8Encoding($false)
$tools = '.claude', '.agents', '.github', '.opencode'
$stale = 0

function Convert-SkillRelativeLinks {
    param(
        [Parameter(Mandatory)][string]$Body,
        [Parameter(Mandatory)][string]$CanonicalDir,
        [Parameter(Mandatory)][string]$TargetDir
    )
    $lines = $Body -split "`n"
    $inFence = $false
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        if ($line -match '^\s*```') { $inFence = -not $inFence; continue }
        if ($inFence) { continue }
        $lines[$i] = [regex]::Replace($line, '\]\(\s*([^)\s]+)(\s+"[^"]*")?\s*\)', {
            param($m)
            $raw = $m.Groups[1].Value
            $titlePart = $m.Groups[2].Value
            if ($raw -match '^(?:https?:|mailto:|tel:|data:|#|<)') { return $m.Value }
            $pathPart, $anchor = $raw, $null
            if ($raw.Contains('#')) { $pathPart, $anchor = $raw.Split('#', 2) }
            if (-not $pathPart) { return $m.Value }
            try {
                $abs = [IO.Path]::GetFullPath((Join-Path $CanonicalDir ([Uri]::UnescapeDataString($pathPart))))
            } catch {
                return $m.Value
            }
            if (-not (Test-Path -LiteralPath $abs)) { return $m.Value }
            $rel = [IO.Path]::GetRelativePath($TargetDir, $abs).Replace('\', '/')
            if ($anchor) { $rel = "$rel#$anchor" }
            return "]($rel$titlePart)"
        })
    }
    return ($lines -join "`n")
}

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
        $m = [regex]::Match($text, '(?s)^---\n(.*?)\n---\n(.*)$')
        if (-not $m.Success) { throw "No frontmatter in $canonical" }
        $frontmatter = $m.Groups[1].Value
        $rawBody = $m.Groups[2].Value
        $notice = "<!-- Auto-synced from $source/$name/SKILL.md by ai/tools/Sync-SkillRedirects.ps1. Edit the canonical file only. -->"

        foreach ($tool in $tools) {
            $target = Join-Path $root "$tool\skills\$name\SKILL.md"
            $targetDir = Split-Path -Parent $target
            $rewrittenBody = Convert-SkillRelativeLinks -Body $rawBody -CanonicalDir $dir.FullName -TargetDir $targetDir
            $expected = "---`n$frontmatter`n---`n`n$notice`n$($rewrittenBody.TrimStart("`n"))"
            if (-not $expected.EndsWith("`n")) { $expected += "`n" }

            $current = if (Test-Path -LiteralPath $target) { [IO.File]::ReadAllText($target, $utf8) -replace "`r`n", "`n" } else { $null }
            if ($current -eq $expected) { continue }
            $stale++
            if ($Check) { Write-Output "stale: $tool/skills/$name/SKILL.md"; continue }
            New-Item -ItemType Directory -Force -Path $targetDir | Out-Null
            [IO.File]::WriteAllText($target, $expected, $utf8)
            Write-Output "updated: $tool/skills/$name/SKILL.md"
        }
    }
}

if ($Check -and $stale) { exit 1 }
Write-Output "redirects ok ($stale changed)"
