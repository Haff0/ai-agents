# Shared helpers for the harness benchmark scripts (dot-sourced).

# What makes up the harness: copied into a snapshot and into every run folder.
$script:HarnessItems = @(
    'CLAUDE.md', 'AGENTS.md', '.gitignore', '.claude', '.codex', '.github', '.cursor',
    'ai', 'ai-project',
    # lessons dir from ai/project.json (paths.lessonsDir), so the kit stays project-neutral
    (Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../../project.json') | ConvertFrom-Json).paths.lessonsDir
)

function Get-BenchWorkspace {
    return (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
}

function Get-BenchHome {
    $root = Join-Path $env:LOCALAPPDATA 'AiKit/bench'
    New-Item -ItemType Directory -Force $root | Out-Null
    return $root
}

function Write-BenchJson {
    param([hashtable]$Data)
    $Data | ConvertTo-Json -Compress -Depth 6
}

# Runs git through the workspace gateway; returns @{ code; out }.
function Invoke-BenchGit {
    param([string]$Dir, [string[]]$GitArgs)
    $gateway = Join-Path (Get-BenchWorkspace) 'ai/tools/git/Invoke-Git.ps1'
    $out = & pwsh -NoProfile -File $gateway -C $Dir @GitArgs 2>&1
    return @{ code = $LASTEXITCODE; out = (@($out) -join "`n") }
}

function Read-BenchCase {
    param([string]$Path)
    $case = Get-Content $Path -Raw | ConvertFrom-Json
    foreach ($field in 'id', 'repo', 'base', 'reference', 'prompt') {
        if (-not $case.$field) { throw "case $Path has no '$field'" }
    }
    if ($case.id -notmatch '^[A-Za-z0-9._-]+$') { throw "case id '$($case.id)' must be letters, digits, '.', '_' or '-'" }
    return $case
}
