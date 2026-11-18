# PreToolUse hook: stop agents from slurping the whole docs tree (docsDir in ai/project.json) into context.
# Blocks (exit 2, message on stderr so the agent can self-correct):
#   - Read of a docs file larger than $MaxBytes without offset/limit
#   - Grep rooted at the docs dir, plansDir or planTasksDir with no glob/type narrowing
#   - Shell commands that cat/Get-Content a docs wildcard
# Never blocks on its own errors.
$ErrorActionPreference = 'Stop'
$MaxBytes = 40KB

function Block([string]$msg) {
    [Console]::Error.WriteLine("doc-read-guard: $msg Start from $docsRel/README.md (index), then open only the specific file you need.")
    exit 2
}

try {
    $p = [Console]::In.ReadToEnd() | ConvertFrom-Json
    $tool = $p.tool_name
    $in = $p.tool_input
    $root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    $cfg = Get-Content -Raw -LiteralPath (Join-Path $root 'ai/project.json') | ConvertFrom-Json
    $docsRel = $cfg.paths.docsDir
    $docs = Join-Path $root $docsRel
    # Roots too broad to Grep without a filter: the docs dir plus the plans and plan-tasks dirs.
    $broad = (@($docsRel, $cfg.paths.plansDir, $cfg.paths.planTasksDir) | Where-Object { $_ } | ForEach-Object { [regex]::Escape($_) }) -join '|'
    $docsWild = [regex]::Escape($docsRel).Replace('/', '[\\/]')

    switch -Regex ($tool) {
        '^Read$' {
            $f = $in.file_path
            if ($f -and -not $in.limit -and -not $in.offset -and (Test-Path -LiteralPath $f -PathType Leaf)) {
                $full = (Resolve-Path -LiteralPath $f).Path
                if ($full.StartsWith($docs, [StringComparison]::OrdinalIgnoreCase)) {
                    $size = (Get-Item -LiteralPath $full).Length
                    if ($size -gt $MaxBytes) {
                        Block ("'$f' is $([int]($size/1KB)) KB. Read it in parts with offset/limit, or Grep it for the section you need.")
                    }
                }
            }
        }
        '^Grep$' {
            $path = $in.path
            if ($path -and -not $in.glob -and -not $in.type) {
                $norm = ($path -replace '\\', '/').TrimEnd('/')
                if ($norm -match "(^|/)($broad)`$") {
                    Block "Grep over '$path' without a glob/type filter would scan too much. Add glob (e.g. '*.md') and a narrower subfolder."
                }
            }
        }
        '^(Bash|PowerShell)$' {
            $cmd = [string]$in.command
            if ($cmd -match "(?i)\b(cat|type|gc|Get-Content|head|tail)\b[^|;&]*$docsWild[\\/][^\s|;&]*\*") {
                Block 'Reading the docs with a wildcard dumps many files into context.'
            }
        }
    }
} catch {
    [Console]::Error.WriteLine("doc-read-guard (ignored): $($_.Exception.Message)")
}
exit 0
