<#
.SYNOPSIS
  Checks that relative Markdown links (files and #anchors) in task logs or any .md files resolve.
.DESCRIPTION
  Static check only: ignores http(s)/mailto links and fenced code blocks. Exit 1 when something is broken.
  With no -Path it checks the log.md files of tasks changed in the working tree (git status) under the
  plan-tasks and jira-tasks dirs.
.EXAMPLE
  pwsh ai/tools/Test-LogLinks.ps1
  pwsh ai/tools/Test-LogLinks.ps1 -Path <plan-tasks-dir>/jt-<project>/<plan-id>
#>
param([string[]]$Path, [string]$Root)
. (Join-Path $PSScriptRoot 'lib/Common.ps1')

$Root = Get-RepoRoot $Root
$cfg = Get-ProjectConfig $Root

function Get-Slug([string]$heading) {
    $s = $heading.Trim().ToLowerInvariant() -replace '[^\p{L}\p{N}\s\-_]', ''
    return ($s -replace '\s', '-')
}

$files = [System.Collections.Generic.List[string]]::new()
if ($Path) {
    foreach ($p in $Path) {
        $full = if ([IO.Path]::IsPathRooted($p)) { $p } else { Join-Path $Root $p }
        if (Test-Path -LiteralPath $full -PathType Container) {
            Get-ChildItem -LiteralPath $full -Filter *.md -Recurse | ForEach-Object { $files.Add($_.FullName) }
        } elseif (Test-Path -LiteralPath $full) { $files.Add((Resolve-Path -LiteralPath $full).Path) }
        else { throw "Not found: $p" }
    }
} else {
    $st = (Invoke-Git -Root $Root -GitArgs @('status', '--porcelain=v1', '-uall')).Lines
    foreach ($l in $st) {
        if ($l.Length -lt 4) { continue }
        $f = $l.Substring(3).Trim('"')
        if ($f -match "^($([regex]::Escape($cfg.paths.planTasksDir))|$([regex]::Escape($cfg.paths.jiraTasksDir)))/.+\.md$") {
            $full = Join-Path $Root $f
            if (Test-Path -LiteralPath $full) { $files.Add($full) }
        }
    }
}

$anchorCache = @{}
function Get-Anchors([string]$file) {
    if (-not $anchorCache.ContainsKey($file)) {
        $set = @{}
        $inFence = $false
        foreach ($l in (Read-TextFile $file) -split "\r?\n") {
            if ($l -match '^\s*```') { $inFence = -not $inFence; continue }
            if (-not $inFence -and $l -match '^#{1,6}\s+(.+?)\s*#*\s*$') { $set[(Get-Slug $Matches[1])] = $true }
        }
        $anchorCache[$file] = $set
    }
    return $anchorCache[$file]
}

$broken = [System.Collections.Generic.List[string]]::new()
$checked = 0
foreach ($file in $files) {
    $dir = Split-Path -Parent $file
    $inFence = $false
    $n = 0
    foreach ($line in (Read-TextFile $file) -split "\r?\n") {
        $n++
        if ($line -match '^\s*```') { $inFence = -not $inFence; continue }
        if ($inFence) { continue }
        $clean = [regex]::Replace($line, '`[^`]*`', '')
        foreach ($m in [regex]::Matches($clean, '\]\(\s*<?([^)\s>]+)>?(?:\s+"[^"]*")?\s*\)')) {
            $target = $m.Groups[1].Value
            if ($target -match '^(https?:|mailto:|tel:|data:)') { continue }
            $checked++
            $pathPart, $anchor = $target, $null
            if ($target.Contains('#')) { $pathPart, $anchor = $target.Split('#', 2) }
            $dest = if ($pathPart) { Join-Path $dir ([Uri]::UnescapeDataString($pathPart)) } else { $file }
            $rel = [IO.Path]::GetRelativePath($Root, $file).Replace('\', '/')
            if (-not (Test-Path -LiteralPath $dest)) { $broken.Add("${rel}:${n}: missing target $target"); continue }
            if ($anchor -and $dest -like '*.md' -and (Test-Path -LiteralPath $dest -PathType Leaf)) {
                if (-not (Get-Anchors (Resolve-Path -LiteralPath $dest).Path).ContainsKey([Uri]::UnescapeDataString($anchor).ToLowerInvariant())) {
                    $broken.Add("${rel}:${n}: missing anchor $target")
                }
            }
        }
    }
}

$broken | ForEach-Object { Write-Output $_ }
Write-Output "files: $($files.Count); links checked: $checked; broken: $($broken.Count)"
if ($broken.Count -gt 0) { exit 1 }
