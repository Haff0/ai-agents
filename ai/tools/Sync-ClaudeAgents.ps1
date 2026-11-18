# Copies subagent definitions from ai/agents/ (source of truth) to .claude/agents/ (where Claude Code reads them).
# Run after adding or editing a file in ai/agents/.
$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$src = Join-Path $repo 'ai\agents'
$dst = Join-Path $repo '.claude\agents'
New-Item -ItemType Directory -Force $dst | Out-Null
Get-ChildItem $src -Filter *.md | Where-Object { $_.Name -ne 'README.md' } | ForEach-Object {
    Copy-Item $_.FullName (Join-Path $dst $_.Name) -Force
    Write-Host "synced $($_.Name)"
}
