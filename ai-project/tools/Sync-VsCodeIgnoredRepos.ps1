<#
.SYNOPSIS
  Hides the build-only worktrees (fast-build, migration) from VS Code Source Control.
.DESCRIPTION
  Part of the `fast-build` and `add-migration` skills. Rewrites `git.ignoredRepositories` in .vscode/settings.json,
  because VS Code matches exact paths only (no wildcards). The list is every existing worktree of the repos in
  ai/project.json whose folder is <worktreesDir>/wt-<Repo>/fast-build, fast-build-* or migration-*, plus the -Add paths.
  Other entries and settings are kept; entries of removed build worktrees are dropped.
  VS Code does not close a repository it has already opened, so register a new worktree with -Add BEFORE creating it.
.EXAMPLE
  pwsh ai-project/tools/Sync-VsCodeIgnoredRepos.ps1 -Add worktree/wt-Stock/migration-ys-12559
  pwsh ai-project/tools/Sync-VsCodeIgnoredRepos.ps1
#>
param(
    [string[]]$Add = @(),
    [string]$Root
)
. (Join-Path $PSScriptRoot '../../ai/tools/lib/Common.ps1')

if (-not $Root) { $Root = Join-Path $PSScriptRoot '../..' }
$Root = Get-RepoRoot $Root
$cfg = Get-ProjectConfig $Root
$rootSlash = $Root.Replace('\', '/') + '/'
$repoNames = @($cfg.repos | ForEach-Object { [regex]::Escape($_) }) -join '|'
$managed = "^$([regex]::Escape($cfg.paths.worktreesDir))/wt-($repoNames)/(fast-build(-[^/]+)?|migration-[^/]+)$"

function ConvertTo-WorkspacePath {
    param([string]$Path)
    $slash = $Path.Replace('\', '/').TrimEnd('/')
    if ($slash.StartsWith($rootSlash, [StringComparison]::OrdinalIgnoreCase)) { return $slash.Substring($rootSlash.Length) }
    return $slash
}

$build = @(foreach ($path in $Add) {
    $rel = ConvertTo-WorkspacePath $path
    if ($rel -notmatch $managed) { throw "Not a build worktree path: '$path'" }
    $rel
})

foreach ($repo in $cfg.repos) {
    $gitRoot = Get-RepoGitRoot -Cfg $cfg -Root $Root -Repo $repo
    if (-not (Test-Path -LiteralPath $gitRoot)) { continue }
    $blocks = ((Invoke-Git -Root $gitRoot -GitArgs @('worktree', 'list', '--porcelain')).Lines -join "`n") -split "`n`n"
    foreach ($block in $blocks) {
        if ($block -notmatch '(?m)^worktree (.+)$') { continue }
        $path = $Matches[1]
        $rel = ConvertTo-WorkspacePath $path
        if ($rel -notmatch $managed -or -not (Test-Path -LiteralPath $path)) { continue }
        # A detached build worktree (mid-rebase) stays hidden; a task branch in such a folder stays visible.
        if ($block -match '(?m)^branch (?!refs/heads/(local/fast-build$|fast-build-|migration-))') { continue }
        $build += $rel
    }
}

$settingsFile = Join-Path $Root '.vscode/settings.json'
$text = if (Test-Path -LiteralPath $settingsFile) { Read-TextFile $settingsFile } else { "{}`n" }
$nl = Get-Newline $text
$property = [regex]'(?m)(?<=^[ \t]*|[{,][ \t]*)"git\.ignoredRepositories"\s*:\s*\[(?<body>[^\]]*)\]'
$found = $property.Match($text)

$kept = @()
if ($found.Success) {
    $body = $found.Groups['body'].Value -replace '(?m)^\s*//.*$', ''
    $kept = @([regex]::Matches($body, '"(?:\\.|[^"\\])*"') | ForEach-Object { $_.Value | ConvertFrom-Json } |
        Where-Object { $_.Replace('\', '/') -notmatch $managed })
}
$entries = @($kept) + @($build | Sort-Object -Unique)
$lines = @($entries | ForEach-Object { "$nl`t`t$(ConvertTo-Json -InputObject ([string]$_) -Compress)" }) -join ','
$close = if ($entries.Count) { "$nl`t]" } else { ']' }
$value = "`"git.ignoredRepositories`": [$lines$close"

if ($found.Success) {
    $new = $text.Substring(0, $found.Index) + $value + $text.Substring($found.Index + $found.Length)
} else {
    $open = [regex]::Match($text, '\A(?:\s|//[^\n]*\n|/\*[\s\S]*?\*/)*\{')
    if (-not $open.Success) { throw "Cannot find the root object in $settingsFile" }
    $rest = $text.Substring($open.Length)
    $separator = if ($rest -match '\A\s*\}') { $nl; $rest = $rest.TrimStart() } else { ',' }
    $new = $open.Value + "$nl`t$value$separator$rest"
}

if ($new -ceq $text) { "unchanged: $($entries.Count) ignored repositories"; return }
[void](New-Item -ItemType Directory -Force (Split-Path $settingsFile))
Write-TextFile $settingsFile $new
"updated: $($entries.Count) ignored repositories$(if ($entries.Count) { ': ' + ($entries -join ', ') })"
