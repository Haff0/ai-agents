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

# Copies harness snapshot <Variant> to $RunDir and adds a junction src -> the workspace src. Returns $RunDir.
# Git isolation is set per process in Invoke-BenchClaude (GIT_CEILING_DIRECTORIES), not by git init, which the gateway refuses.
function New-BenchRunFolder {
    param([string]$RunDir, [string]$Variant)
    $snapshot = Join-Path (Get-BenchHome) "harness/$Variant"
    if (-not (Test-Path $snapshot)) { throw "no harness snapshot '$Variant'; create it with Save-HarnessSnapshot.ps1" }
    if (Test-Path $RunDir) { throw "run folder exists: $RunDir" }
    robocopy $snapshot $RunDir /E /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "copying snapshot '$Variant' failed (robocopy $LASTEXITCODE)" }
    New-Item -ItemType Junction -Path (Join-Path $RunDir 'src') -Target (Join-Path (Get-BenchWorkspace) 'src') | Out-Null
    return $RunDir
}

# Runs `claude -p` in $RunDir with the prompt file on stdin and hard caps; writes stdout to $OutFile.
# $Options: MaxBudgetUsd, PermissionMode, Model, Effort, MaxTurns, TimeoutSec, OutputFormat ('json' or 'stream-json').
function Invoke-BenchClaude {
    param([string]$RunDir, [string]$PromptFile, [string]$OutFile, [hashtable]$Options)
    $format = if ($Options.OutputFormat) { $Options.OutputFormat } else { 'json' }
    $argv = @('-p', '--output-format', $format, '--max-budget-usd', "$($Options.MaxBudgetUsd)", '--permission-mode', $Options.PermissionMode, '--no-session-persistence')
    if ($format -eq 'stream-json') { $argv += '--verbose' }   # claude -p requires --verbose for stream-json
    if ($Options.Model) { $argv += @('--model', $Options.Model) }
    if ($Options.Effort) { $argv += @('--effort', $Options.Effort) }
    $info = [Diagnostics.ProcessStartInfo]::new((Get-Command claude).Source)
    foreach ($a in $argv) { $info.ArgumentList.Add($a) }
    $info.WorkingDirectory = $RunDir
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.Environment['CLAUDE_CODE_MAX_TURNS'] = "$($Options.MaxTurns)"
    $info.Environment['AI_CALL_DEPTH'] = '1'   # the measured agent may not call other AIs
    # Git in the run folder must not find the workspace root repo above it, so docs scripts cannot commit or push there.
    $info.Environment['GIT_CEILING_DIRECTORIES'] = (Split-Path -Parent $RunDir)
    $info.Environment.Remove('CLAUDE_PROJECT_DIR') | Out-Null
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = [Diagnostics.Process]::Start($info)
    $stdout = $p.StandardOutput.ReadToEndAsync()
    $stderr = $p.StandardError.ReadToEndAsync()
    $p.StandardInput.Write((Get-Content $PromptFile -Raw))
    $p.StandardInput.Close()
    $timedOut = -not $p.WaitForExit($Options.TimeoutSec * 1000)
    if ($timedOut) { $p.Kill($true); $p.WaitForExit() }
    Set-Content $OutFile $stdout.Result -Encoding utf8
    return @{ exitCode = $p.ExitCode; timedOut = $timedOut; wallMs = $sw.ElapsedMilliseconds; stderr = $stderr.Result }
}

# Reads the final result of a claude -p output file: a single JSON object (--output-format json) or the last
# {"type":"result"} line of a stream-json file. Returns turns, cost and new tokens (input + cache write + output).
function Get-BenchUsage {
    param([string]$OutFile)
    $j = $null
    try { $j = Get-Content $OutFile -Raw | ConvertFrom-Json -ErrorAction Stop } catch { }
    if (-not $j -or $j -is [array] -or -not $j.usage) {
        $j = $null
        foreach ($line in [Linq.Enumerable]::Reverse([string[]]@(Get-Content $OutFile -ErrorAction SilentlyContinue))) {
            try { $o = $line | ConvertFrom-Json -ErrorAction Stop } catch { continue }
            if ($o.type -eq 'result') { $j = $o; break }
        }
    }
    if (-not $j) { return [ordered]@{ parsed = $false } }
    $u = $j.usage
    $newTokens = [int64]$u.input_tokens + [int64]$u.cache_creation_input_tokens + [int64]$u.output_tokens
    return [ordered]@{
        parsed = $true; subtype = $j.subtype; isError = $j.is_error; turns = $j.num_turns
        durationMs = $j.duration_ms; costUsd = $j.total_cost_usd; newTokens = $newTokens
        cacheReadTokens = [int64]$u.cache_read_input_tokens; outputTokens = [int64]$u.output_tokens
    }
}
