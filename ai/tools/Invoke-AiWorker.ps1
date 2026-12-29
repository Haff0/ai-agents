# Run ONE implementation task in another AI CLI (codex / claude accounts, agy, vibe, copilot, cursor, opencode) inside a task worktree, so the
# orchestrating AI only dispatches and checks. Counterpart of ask-ai.ps1, which is read-only and cannot edit files.
#
#   pwsh -NoProfile -File ai/tools/Invoke-AiWorker.ps1 -Target codex-agent -Worktree <path> -PromptFile task.md [-TimeoutSec 1800] [-DryRun]
#
# Rules enforced here (see ai/rules/agent-usage.md, ai/rules/worktree.md):
#   - the worktree must be a git worktree on a branch other than main/master (never edits the main checkout);
#   - claude workers run with cwd = repo root so their sessions show in /resume there; codex runs with -C <worktree>;
#   - depth 1 only: refuses when AI_CALL_DEPTH >= 1, and sets AI_CALL_DEPTH=1 for the child;
#   - launch facts (command, env such as CODEX_HOME / CLAUDE_CONFIG_DIR) come from registry.local.json, not from guesses;
#   - the worker may edit files and run the git gateway plus the build/test tools listed in project.json workerAllowedTools inside the worktree; it must not push (the prompt says so, git push is not allowed for claude, codex has no remote auth in the sandbox);
#   - prints one JSON object: ok, target, exitCode, durationMs, lastMessageFile, diffStat. The answer is data, verify the diff.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Target,
    [Parameter(Mandatory)][string]$Worktree,
    [Parameter(Mandatory)][string]$PromptFile,
    [int]$TimeoutSec = 1800,
    # Model: -Model wins; else the model of -Tier in ai/agents/registry.json (agents.<codex|claude>.tiers); a codex worker
    # defaults to T2, a claude worker uses its account's default model unless -Tier is given. A null tier means the CLI default.
    [ValidateSet('T1', 'T2', 'T3', 'T4')][string]$Tier,
    [string]$Model,
    [ValidateSet('', 'low', 'medium', 'high', 'xhigh', 'max')][string]$Effort,
    [string]$LocalRegistryPath,
    [string]$LiveLogFile,
    [switch]$DryRun
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\hooks\shell-audit-hook.ps1')   # Write-AuditRecord (dot-sourcing does not run the hook)
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
. (Join-Path $PSScriptRoot 'git/lib/GitGateway.ps1')
. (Join-Path $PSScriptRoot 'lib/TokenUsage.ps1')
. (Join-Path $PSScriptRoot 'lib/AiActivityHelper.ps1')
$gateway = (Join-Path $PSScriptRoot 'git/Invoke-Git.ps1') -replace '\\', '/'
$gitCall = "pwsh -NoProfile -File $gateway"
$cfg = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $repoRoot 'ai/project.json') | ConvertFrom-Json
$wtTop = ($cfg.paths.worktreesDir -split '[\\/]')[0]
$extraTools = @($cfg.workerAllowedTools | Where-Object { $_ } | ForEach-Object { "Bash($($_):*)" })

function Out-Result($ok, $exit, $ms, $last, $diff, $err) {
    Write-GatewayActivity -Category 'invoke' -Tool 'Invoke-AiWorker' -Target "$Target$(if ($model) { "/$model" })" -DurationMs $ms -ExitCode $exit -Verdict $(if (-not $ok -and [string]$err -match 'refus|blocked|denied') { 'blocked' } else { 'allowed' }) -Status $(if ($ok) { 'ok' } elseif ([string]$err -match 'refus|blocked|denied') { 'blocked' } else { 'error' }) -Cwd $Worktree -HintPath $Worktree
    [Console]::Out.WriteLine(([ordered]@{ ok = $ok; target = $Target; exitCode = $exit; durationMs = $ms; lastMessageFile = $last; diffStat = $diff; error = $err } | ConvertTo-Json -Compress))
    exit ($(if ($ok) { 0 } else { 1 }))
}

# One `cross-ai-call` record per worker that really started (via=worker), same file and shape as ask-ai.ps1 so
# Get-AiUsageReport.ps1 counts it. The prompt is never written, only the length and hash of the caller's brief.
function Write-WorkerAudit([bool]$Ok, $Exit, [long]$Ms, $Err, [string]$PromptText, $Usage = $null) {   # $Err untyped: a [string] parameter would turn $null into ""
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes($PromptText)
        Write-AuditRecord -Record ([ordered]@{
                type = 'cross-ai-call'; ts = (Get-Date).ToString('o'); ai = $(if ($env:AI_CALLER) { $env:AI_CALLER } else { 'unknown' })
                target = $Target; via = 'worker'; launched = $true; depth = [int]($env:AI_CALL_DEPTH); ok = $Ok; error = $Err; exitCode = $Exit
                durationMs = $Ms; model = $model; effort = $(if ($Effort) { $Effort } else { $null }); promptChars = $PromptText.Length
                promptSha256 = ([BitConverter]::ToString([Security.Cryptography.SHA256]::HashData($bytes)) -replace '-', '').ToLowerInvariant()
                usage = $Usage   # plan 082: { inputTokens, cachedInputTokens, outputTokens, totalTokens, costUsd } or null when the CLI did not report it
                servedModels = $servedModels   # claude only: the models that really ran; null for the other CLIs
            })
    }
    catch { [Console]::Error.WriteLine("Invoke-AiWorker: audit record not written: $($_.Exception.Message)") }
}

if ([int]($env:AI_CALL_DEPTH) -ge 1) { Out-Result $false $null 0 $null $null 'nested call refused (AI_CALL_DEPTH >= 1)' }
if (-not (Test-Path -LiteralPath $PromptFile)) { Out-Result $false $null 0 $null $null "prompt file not found: $PromptFile" }
if (-not (Test-Path -LiteralPath $Worktree)) { Out-Result $false $null 0 $null $null "worktree not found: $Worktree" }

$wt = (Resolve-Path -LiteralPath $Worktree).Path
$branch = (Invoke-GatedGit -Root $wt -GitArgs 'rev-parse', '--abbrev-ref', 'HEAD' 2>$null)
if (-not $branch) { Out-Result $false $null 0 $null $null 'not a git worktree' }
if ($branch -in 'main', 'master', 'HEAD') { Out-Result $false $null 0 $null $null "refusing branch '$branch': use a task worktree on its own branch" }
if ($wt -notmatch '[\\/]wt-[^\\/]+[\\/][^\\/]+') { Out-Result $false $null 0 $null $null "worktree must be worktree\wt-<Repo>\<slug> made by ai/tools/New-TaskWorktree.ps1 (ai/rules/worktree.md): $wt" }
if ($wt -eq $repoRoot) { Out-Result $false $null 0 $null $null 'refusing the main checkout' }

# Env and launch facts from this machine's registry.
$envMap = @{}
$localPath = if ($LocalRegistryPath) { $LocalRegistryPath } else { Join-Path $repoRoot 'ai\agents\registry.local.json' }
$entry = $null
if (Test-Path -LiteralPath $localPath) {
    $reg = Get-Content -Raw -Encoding UTF8 -LiteralPath $localPath | ConvertFrom-Json
    $entry = if ($reg.targets) { $reg.targets.$Target } else { $null }
}
if ($entry -and $entry.env) { foreach ($p in $entry.env.PSObject.Properties) { $envMap[$p.Name] = [string]$p.Value } }
$baseFamily = if ($entry -and $entry.extends) { [string]$entry.extends } else { $Target }
$family = if ($baseFamily -like 'codex*') { 'codex' } elseif ($baseFamily -like 'claude*') { 'claude' } elseif ($baseFamily -like 'agy*') { 'agy' } elseif ($baseFamily -like 'vibe*') { 'vibe' } elseif ($baseFamily -like 'copilot*') { 'copilot' } elseif ($baseFamily -like 'cursor*') { 'cursor' } elseif ($baseFamily -like 'opencode*') { 'opencode' } else { $null }
if (-not $family) { Out-Result $false $null 0 $null $null "unknown target family: $Target" }
if ($Target -notin 'codex', 'claude', 'agy', 'vibe', 'copilot', 'cursor', 'opencode' -and -not $entry) { Out-Result $false $null 0 $null $null "target '$Target' is not in registry.local.json" }
if ($Model -and $Model -notmatch '^[A-Za-z0-9][A-Za-z0-9._:/-]*$') { Out-Result $false $null 0 $null $null "invalid model id: $Model" }

# Plan 082: lean flags and the default effort by tier come from the registry entry of the family.
$leanWorker = @()
$regAgent = $null
$registryPath0 = Join-Path $repoRoot 'ai\agents\registry.json'
if (Test-Path -LiteralPath $registryPath0) { $regAgent = (Get-Content -Raw -Encoding UTF8 -LiteralPath $registryPath0 | ConvertFrom-Json).agents.PSObject.Properties[$family] }
if ($regAgent -and $regAgent.Value.PSObject.Properties['leanFlags']) { $leanCfg = $regAgent.Value.leanFlags } else { $leanCfg = $null }
if ($leanCfg -and $leanCfg.PSObject.Properties['worker']) { $leanWorker = @($leanCfg.worker | Where-Object { $null -ne $_ }) }

# Model for this run (see the parameter comment above).
$tierName = if ($Tier) { $Tier } elseif ($family -in 'codex', 'vibe') { 'T2' } else { $null }
$model = $Model
$registryPath = Join-Path $repoRoot 'ai\agents\registry.json'
if (-not $model -and $tierName -and (Test-Path -LiteralPath $registryPath)) {
    $tiers = (Get-Content -Raw -Encoding UTF8 -LiteralPath $registryPath | ConvertFrom-Json).agents.$family.tiers
    if ($tiers) { $model = $tiers.$tierName }
}

if (-not $Effort -and $tierName -and $leanCfg -and $leanCfg.PSObject.Properties['effortByTier'] -and $leanCfg.effortByTier.PSObject.Properties[$tierName]) { $Effort = [string]$leanCfg.effortByTier.$tierName }

# claude: hard turn cap by tier (T2 when no tier is given), so a stuck worker stops with a result and usage instead of being killed at the timeout.
$maxTurns = $null
$turnTier = if ($tierName) { $tierName } else { 'T2' }
if ($family -eq 'claude' -and $leanCfg -and $leanCfg.PSObject.Properties['maxTurnsByTier'] -and $leanCfg.maxTurnsByTier.PSObject.Properties[$turnTier]) { $maxTurns = [int]$leanCfg.maxTurnsByTier.$turnTier }

# vibe runs only the free model (--max-price 0), which accepts the thinking levels low, high and max. Any other level is an API 400
# ("reasoning_effort 'medium' is not supported"), so map the levels the callers use (profiles, -Effort) onto the nearest supported one.
if ($family -eq 'vibe' -and $Effort) { $Effort = switch ($Effort) { 'medium' { 'low' } 'xhigh' { 'max' } default { $Effort } } }

# The task worktree lives under <repo>/<worktreesDir>/, so deny edits to every other top-level folder of the main checkout and to each file already in its root (new files in the root are not covered by a rule).
$denyMain = @(Get-ChildItem -LiteralPath $repoRoot -Force | Where-Object { $_.Name -ne $wtTop } | ForEach-Object { if ($_.PSIsContainer) { "Edit(/$($_.Name)/**)" } else { "Edit(/$($_.Name))" } })
$lastFile = Join-Path $wt ".ai-worker-$Target-last.md"
$cmdOverride = if ($entry -and $entry.command -and [string]$entry.command -match '^[A-Za-z0-9_.-]+$') { [string]$entry.command } else { $null }
$promptAsArg = $false
if ($family -eq 'codex') {
    $cmd = if ($cmdOverride) { $cmdOverride } else { 'codex' }
    $argv = @('exec') + $(if ($model) { @('-m', $model) } else { @() }) + $(if ($Effort) { @('-c', "model_reasoning_effort=`"$Effort`"") } else { @() }) + @('-s', 'workspace-write') + $leanWorker + @('--json', '-C', $wt, '-o', $lastFile, '-')   # --json: JSONL events on stdout (ai/tools/lib/CodexEvents.ps1 turns them into live-log text and run activity)
    # The Windows sandbox of codex runs commands under a restricted token that cannot open a per-user install under the
    # user profile (a per-user pwsh.exe fails with "Access is denied"). Drop such PATH entries for the codex process so it
    # falls back to a shell the sandbox can start (Windows PowerShell); a machine-wide pwsh stays on PATH.
    if ($IsWindows -and -not $envMap.ContainsKey('PATH') -and $env:USERPROFILE) {
        $userRoot = $env:USERPROFILE.TrimEnd('\') + '\'
        $kept = @($env:PATH -split ';' | Where-Object {
                $_ -and -not ($_.StartsWith($userRoot, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath (Join-Path $_ 'pwsh.exe')))
            })
        if ($kept.Count -lt @($env:PATH -split ';' | Where-Object { $_ }).Count) { $envMap['PATH'] = $kept -join ';' }
    }
}
elseif ($family -eq 'vibe') {
    # Plan 082 phase 10: vibe (Mistral) as a light code-writing worker. auto-approve (a headless run cannot answer prompts; accept-edits rejected most shell calls),
    # --max-price 0 (never spends money), a token cap by tier, a time limit below the worker timeout, usage and cost from export.json in --output-dir.
    $cmd = if ($cmdOverride) { $cmdOverride } else { 'vibe' }
    if ($IsWindows -and -not (Get-Command $cmd -ErrorAction SilentlyContinue)) {
        # A long-running parent may predate the user adding the vibe folder (~\.local\bin) to PATH: look in the saved PATH too.
        $savedPath = @('User', 'Machine' | ForEach-Object { [Environment]::GetEnvironmentVariable('PATH', $_) -split ';' } | Where-Object { $_ })
        $found = @($savedPath | ForEach-Object { Join-Path $_ "$cmd.exe" } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf }) | Select-Object -First 1
        if ($found) { $cmd = $found }
    }
    $vibeDir = Join-Path ([IO.Path]::GetTempPath()) ('ai-worker-vibe-' + [guid]::NewGuid().ToString('N'))
    $vibePrompt = Join-Path $vibeDir 'prompt.md'
    $maxTokens = 300000
    if ($leanCfg -and $leanCfg.PSObject.Properties['maxTokensByTier'] -and $tierName -and $leanCfg.maxTokensByTier.PSObject.Properties[$tierName]) { $maxTokens = [int]$leanCfg.maxTokensByTier.$tierName }
    $argv = @('--workdir', $wt, '--prompt-file', $vibePrompt, '--approval-policy', 'auto-approve', '--output', 'json', '--max-price', '0', '--max-tokens', "$maxTokens", '--time-limit', "$([Math]::Max(60, $TimeoutSec - 30))", '--trust', '--output-dir', $vibeDir) + $(if ($model) { @('--model', $model) } else { @() }) + $(if ($Effort) { @('--thinking', $Effort) } else { @() }) + $leanWorker
}
elseif ($family -eq 'agy') {
    $cmd = if ($cmdOverride) { $cmdOverride } else { 'agy' }
    $argv = @('--mode', 'accept-edits', '--add-dir', $wt) + $(if ($model) { @('--model', $model) } else { @() }) + $(if ($Effort) { @('--effort', $Effort) } else { @() }) + @('--output-format', 'json', '--print')
    $promptAsArg = $true
}
elseif ($family -eq 'copilot') {
    # GitHub Copilot CLI: -C sets the working directory, which also limits file access to the worktree (plus temp).
    # -p runs deny every tool no allow rule approves: allow file writes, the build/test tools of workerAllowedTools and
    # `ai-git` (ai/tools/git/bin, put first on PATH: git through the gateway; shell rules match by command name only, so the
    # gateway's own pwsh command line cannot be allowed without allowing every pwsh). Deny every direct git command (deny
    # wins over allow). Never --allow-all/--yolo/--add-dir. Prompt is the value of -p.
    $cmd = if ($cmdOverride) { $cmdOverride } else { 'copilot' }
    $argv = @('-C', $wt, '--allow-tool', 'write', '--allow-tool', 'shell(ai-git:*)') + @($cfg.workerAllowedTools | Where-Object { $_ } | ForEach-Object { '--allow-tool'; "shell($($_):*)" }) +
        @('--deny-tool', 'shell(git:*)', '--deny-tool', 'shell(git.exe:*)') + $(if ($model) { @('--model', $model) } else { @() }) + @('-s', '-p')
    if (-not $envMap.ContainsKey('PATH')) { $envMap['PATH'] = (Join-Path $PSScriptRoot 'git\bin') + [IO.Path]::PathSeparator + $env:PATH }
    $promptAsArg = $true
}
elseif ($family -eq 'cursor') {
    # Cursor Agent: --print rejects every shell command without --force, and ignores allow/deny rules of .cursor/cli.json.
    # So the worker runs with --force and the guard is a beforeShellExecution hook in <worktree>/.cursor/hooks.json
    # (git-guard: direct git blocked, the gateway allowed; build-guard: builds only as build-test.md allows), written
    # for the run and removed afterwards (see $cursorHooks below). The gateway refuses push at AI_CALL_DEPTH >= 1.
    # --trust trusts only --workspace. Never --yolo/--sandbox/--add-dir/--approve-mcps.
    $cmd = if ($cmdOverride) { $cmdOverride } else { 'cursor-agent' }
    $pre = @()
    if ($IsWindows) {
        # The installer's cursor-agent.cmd cannot carry a multi-line prompt argument: start its bundled node.exe + index.js
        # (newest version folder) instead. The install folder may be only in the saved user PATH of an older parent process.
        $dirs = @($env:PATH -split ';') + @('User', 'Machine' | ForEach-Object { [Environment]::GetEnvironmentVariable('PATH', $_) -split ';' }) | Where-Object { $_ }
        $launcher = @($dirs | ForEach-Object { Join-Path $_ "$cmd.cmd" } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf }) | Select-Object -First 1
        if ($launcher) {
            $ver = @(Get-ChildItem -LiteralPath (Join-Path (Split-Path -Parent $launcher) 'versions') -Directory -ErrorAction SilentlyContinue |
                    Where-Object { (Test-Path -LiteralPath (Join-Path $_.FullName 'node.exe')) -and (Test-Path -LiteralPath (Join-Path $_.FullName 'index.js')) } |
                    Sort-Object Name -Descending) | Select-Object -First 1
            if ($ver) { $cmd = Join-Path $ver.FullName 'node.exe'; $pre = @((Join-Path $ver.FullName 'index.js')) }
        }
    }
    $argv = $pre + @('-p', '--force', '--trust', '--workspace', $wt, '--output-format', 'json') + $(if ($model) { @('--model', $model) } else { @() })
    $promptAsArg = $true
    # The worktree's own .cursor/hooks.json is used only when it already runs git-guard; otherwise the worker is refused.
    $cursorHooksPath = Join-Path $wt '.cursor\hooks.json'
    $cursorHooksDirNew = -not (Test-Path -LiteralPath (Join-Path $wt '.cursor'))
    $cursorHooks = $null
    if (Test-Path -LiteralPath $cursorHooksPath) {
        if ((Get-Content -Raw -LiteralPath $cursorHooksPath) -notmatch 'git-guard-hook\.ps1') { Out-Result $false $null 0 $null $null "$cursorHooksPath exists without git-guard-hook.ps1: refusing a cursor worker with --force" }
    }
    else {
        $hookCmd = { param($name) "pwsh -NoProfile -ExecutionPolicy Bypass -File `"$((Join-Path $repoRoot "ai/hooks/$name") -replace '\\', '/')`" -Client cursor" }
        $cursorHooks = ([ordered]@{ version = 1; hooks = [ordered]@{ beforeShellExecution = @(
                        [ordered]@{ command = (& $hookCmd 'git-guard-hook.ps1'); timeout = 30; failClosed = $true },
                        [ordered]@{ command = (& $hookCmd 'build-guard-hook.ps1'); timeout = 30; failClosed = $true }) } } | ConvertTo-Json -Depth 6)
    }
}
elseif ($family -eq 'opencode') {
    # OpenCode: `run --auto` approves every permission that is not explicitly denied, so the guard is the permission block
    # passed in OPENCODE_CONFIG_CONTENT (deny wins over --auto): direct git and direct dotnet build/test/msbuild/publish/run
    # denied (L-008), the gateway allowed, file access outside the worktree (external_directory) denied. --standalone is
    # required: without it `run` talks to the shared background service, which never sees this process's environment and
    # so ignores the guard (checked on opencode 2.5.1). The gateway refuses push at AI_CALL_DEPTH >= 1. Never --worktree/--fork.
    $cmd = if ($cmdOverride) { $cmdOverride } else { 'opencode' }
    $argv = @('run', '--standalone', '--auto', '--format', 'json') + $(if ($model) { @('--model', $model) } else { @() })
    $shellRules = [ordered]@{ '*' = 'allow' }
    foreach ($p in 'git', 'git *', 'git.exe', 'git.exe *', '*/git *', '*\git.exe *', 'msbuild*', 'msbuild.exe*') { $shellRules[$p] = 'deny' }
    foreach ($verb in 'build', 'test', 'msbuild', 'publish', 'run') { $shellRules["dotnet $verb*"] = 'deny'; $shellRules["dotnet.exe $verb*"] = 'deny' }
    $envMap['OPENCODE_CONFIG_CONTENT'] = ([ordered]@{ permission = [ordered]@{ edit = 'allow'; bash = $shellRules; shell = $shellRules; external_directory = 'deny' } } | ConvertTo-Json -Depth 5 -Compress)
    $promptAsArg = $true
}
else {
    $cmd = if ($cmdOverride) { $cmdOverride } else { 'claude' }
    # The session is saved (so /resume shows it) under the repo root, which is the cwd for claude; the task worktree is added as an allowed directory.
    $argv = @('-p', '--output-format', 'stream-json', '--verbose') + $(if ($model) { @('--model', $model) } else { @() }) + $(if ($Effort) { @('--effort', $Effort) } else { @() }) + $(if ($maxTurns) { @('--max-turns', "$maxTurns") } else { @() }) + @('--permission-mode', 'acceptEdits', '--add-dir', $wt) + $leanWorker + @('--allowedTools') + $extraTools +
        @("Bash($($gitCall):*)",
        '--disallowedTools', "Bash($gitCall push*)", "Bash($gitCall * push*)") + $denyMain
}

if ($DryRun) {
    [Console]::Out.WriteLine(([ordered]@{ dryRun = $true; target = $Target; cwd = $wt; branch = $branch; model = $model; effort = $(if ($Effort) { $Effort } else { $null }); command = $cmd; args = $argv; env = @($envMap.Keys) } | ConvertTo-Json -Compress))
    exit 0
}

$prompt = Get-Content -Raw -Encoding UTF8 -LiteralPath $PromptFile
$brief = $prompt   # the caller's text; the audit measures this, not the instructions added below
$runDir = $wt
if ($family -eq 'claude') {
    $runDir = $repoRoot
    $prompt = "Work ONLY inside this task worktree: $wt (branch $branch). Edit files there by absolute path and build or test them with the fast-build skill, never with dotnet build, dotnet test or msbuild directly. Never edit or commit in $repoRoot itself (edits there are denied). The worktree already exists: do not create or remove worktrees. Do not write task logs or documentation files; report what you did in your final reply and the orchestrator logs it.`n`n" + $prompt
}
elseif ($family -eq 'vibe') {
    $prompt = "Work ONLY inside this task worktree: $wt (branch $branch). Use paths relative to $wt; never read or write anything outside $wt and never create or remove worktrees. Do not write task logs or documentation files; report what you did in your final reply.`n`n" + $prompt
    New-Item -ItemType Directory -Force -Path $vibeDir | Out-Null
    # A long-running parent (for example the Claude desktop app) may predate the user setting MISTRAL_API_KEY:
    # take it from the user scope so vibe can start. The value is never printed.
    if (-not $env:MISTRAL_API_KEY -and $IsWindows) {
        $userKey = [Environment]::GetEnvironmentVariable('MISTRAL_API_KEY', 'User')
        if ($userKey) { $env:MISTRAL_API_KEY = $userKey }
    }
    # Header written once, into the file vibe reads; the generic prefix further down never reaches this file.
    # The run is headless and nobody can answer an approval prompt. Under accept-edits every shell call outside a small read-only allowlist was rejected
    # ("Tool call denied ... needs approval, which a headless run cannot give"; checked on vibe 3.2.1), so the worker uses auto-approve (set by the user 2026-12-09).
    # What still limits it: the free model only (--max-price 0), a token cap, a time limit, and the rules told here. The shell tool of vibe is bash.
    $vibeHeader = "This is a headless run: tool calls run without approval. The shell tool is bash. Stay inside the task worktree; do not touch anything outside it. Never start git directly: every git command goes through the gateway: $gitCall -C `"$wt`" <git command> ... Never push, never force, never delete branches or worktrees, never change the git config, never install software and never print or read secrets.`n`n"
    [IO.File]::WriteAllText($vibePrompt, ($vibeHeader + $prompt), [Text.UTF8Encoding]::new($false))
}
elseif ($family -in 'agy', 'copilot', 'cursor', 'opencode') {
    $prompt = "Work ONLY inside this task worktree: $wt (branch $branch). Never edit outside $wt and never create or remove worktrees. Do not write task logs or documentation files; report what you did in your final reply.`n`n" + $prompt
}
$gitHow = if ($family -eq 'copilot') { "ai-git -C `"$wt`" <git command> ... (ai-git is the gateway wrapper on PATH; no other shell form of git is allowed)" } else { "$gitCall -C `"$wt`" <git command> ..." }
$prompt = "Never start git directly. Every git command goes through the gateway: $gitHow Do not push (the gateway refuses it for workers).`n`n" + $prompt
if ($family -eq 'cursor') {
    # The guard hook for --force lives in the worktree only during the run; nothing of it may reach the diff.
    $removeCursorHooks = {
        if (-not $cursorHooks) { return }
        Remove-Item -LiteralPath $cursorHooksPath -Force -ErrorAction SilentlyContinue
        if ($cursorHooksDirNew) { Remove-Item -LiteralPath (Join-Path $wt '.cursor') -Force -Recurse -ErrorAction SilentlyContinue }
    }
    if ($cursorHooks) {
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $cursorHooksPath) | Out-Null
        [IO.File]::WriteAllText($cursorHooksPath, $cursorHooks, [Text.UTF8Encoding]::new($false))
    }
}
else { $removeCursorHooks = {} }
$taskRunId = $env:AI_TASK_RUN_ID
$isCodex = ($family -eq 'codex')
$libDir = Join-Path $PSScriptRoot 'lib'
$agentRole = $env:AI_AGENT_ROLE
if ($taskRunId) { try { . (Join-Path $libDir 'RunState.ps1') } catch { $taskRunId = $null } }   # needed here for the diff fallback below
if ($LiveLogFile) {
    $lp = Split-Path -Parent $LiveLogFile
    if ($lp -and -not (Test-Path -LiteralPath $lp)) { New-Item -ItemType Directory -Force -Path $lp | Out-Null }
}
$sw = [Diagnostics.Stopwatch]::StartNew()
$job = Start-Job -ArgumentList $cmd, $argv, $runDir, $prompt, $envMap, $promptAsArg, $LiveLogFile, $taskRunId, $isCodex, $libDir, $agentRole, $model, ($family -eq 'claude') -ScriptBlock {
    param($cmd, $argv, $runDir, $prompt, $envMap, $promptAsArg, $liveLog, $taskRunId, $isCodex, $libDir, $agentRole, $model, $isClaude)
    foreach ($k in $envMap.Keys) { Set-Item -Path "Env:$k" -Value $envMap[$k] }
    $env:AI_CALL_DEPTH = '1'
    if ($taskRunId) { $env:AI_TASK_RUN_ID = $taskRunId }
    $utf8 = [Text.UTF8Encoding]::new($false)
    [Console]::InputEncoding = $utf8
    [Console]::OutputEncoding = $utf8   # without this Vietnamese text in the worker's reply is garbled
    Set-Location -LiteralPath $runDir
    $buf = New-Object Text.StringBuilder
    # Codex prints JSONL events (--json). Turn each into a readable live-log line and, for a run, an activity record.
    # None of this may fail the worker: on any problem the raw line is written as before.
    $codexOk = $false
    $recordOk = $false
    $codexState = $null
    $stat = @{ activities = 0 }
    $claudeOk = $false
    if ($isClaude) { try { . (Join-Path $libDir 'TokenUsage.ps1'); . (Join-Path $libDir 'ClaudeStreamEvents.ps1'); $claudeOk = $true } catch { $claudeOk = $false } }
    if ($isClaude -and $claudeOk -and $taskRunId) {
        try { . (Join-Path $libDir 'RunState.ps1'); $recordOk = $true } catch { $recordOk = $false }
    }
    if ($isCodex) {
        try {
            . (Join-Path $libDir 'CodexEvents.ps1')
            . (Join-Path $libDir 'TokenUsage.ps1')
            $codexState = New-CodexEventState
            $codexOk = $true
        }
        catch { $codexOk = $false }
        if ($codexOk -and $taskRunId) {
            try { . (Join-Path $libDir 'RunState.ps1'); $recordOk = $true } catch { $recordOk = $false }
        }
    }
    $addActivity = {
        param($act)
        try {
            Add-AiToolActivity -RunId $taskRunId -Ai $(if ($isClaude) { 'claude' } else { 'codex' }) -Category $act.Category -Tool $act.Tool -Target $act.Target -Detail $act.Detail -AgentRole $agentRole -Model $model
            $stat.activities++
        }
        catch { }
    }
    $liveText = {
        param([string]$line)
        $text = $line
        if ($codexOk) {
            try {
                $ev = ConvertFrom-CodexEventLine -Line $line -State $codexState
                if ($ev) {
                    $text = $ev.Text
                    if ($recordOk) { foreach ($act in $ev.Activities) { & $addActivity $act } }
                }
                elseif ($line.TrimStart().StartsWith('{')) { $text = $null }   # event noise (turn.started, unknown types)
            }
            catch { $text = $line }
        }
        return $text
    }
    if ($promptAsArg) {
        $fullArgs = @($argv) + @($(if ($prompt.StartsWith('-')) { ' ' + $prompt } else { $prompt }))
        & $cmd @fullArgs 2>&1 | ForEach-Object {
            $line = "$_"
            [void]$buf.AppendLine($line)
            if ($liveLog) { try { [IO.File]::AppendAllText($liveLog, "$line`n", $utf8) } catch { } }
        }
    }
    else {
        $prompt | & $cmd @argv 2>&1 | ForEach-Object {
            $line = "$_"
            [void]$buf.AppendLine($line)   # the raw line stays in the result buffer
            if ($claudeOk) {
                try {
                    $claudeEvent = ConvertFrom-ClaudeEventLine -Line $line
                    $shown = if ($claudeEvent) { $claudeEvent.Text } else { $line }
                    if ($recordOk -and $claudeEvent) { foreach ($act in $claudeEvent.Activities) { & $addActivity $act } }
                } catch { $shown = $line }
            }
            else { $shown = if ($codexOk) { & $liveText $line } else { $line } }
            if ($liveLog -and $null -ne $shown -and ($shown -ne '' -or -not $codexOk)) { try { [IO.File]::AppendAllText($liveLog, "$shown`n", $utf8) } catch { } }
        }
    }
    $exitCode = $LASTEXITCODE
    if ($codexOk -and $recordOk) {
        # Items that started but never reported completion still count as activity.
        try { foreach ($act in @(Get-CodexPendingActivities -State $codexState)) { & $addActivity $act } } catch { }
    }
    [pscustomobject]@{ exit = $exitCode; out = $buf.ToString(); codexActivities = $stat.activities; codexUsage = $(if ($codexOk) { try { Get-CodexStateUsage -State $codexState } catch { $null } } else { $null }) }
}
if (-not (Wait-Job $job -Timeout $TimeoutSec)) {
    Stop-Job $job; Remove-Job $job -Force
    & $removeCursorHooks
    Write-WorkerAudit $false $null $sw.ElapsedMilliseconds "timeout after ${TimeoutSec}s" $brief
    Out-Result $false $null $sw.ElapsedMilliseconds $null $null "timeout after ${TimeoutSec}s"
}
$res = Receive-Job $job; Remove-Job $job -Force
& $removeCursorHooks
if ($isCodex -and $taskRunId -and [int]$res.codexActivities -eq 0) {
    # No usable event reached the run (old CLI, other event shape): record the files the worktree shows as changed.
    try {
        foreach ($entry in @(Invoke-GatedGit -Root $wt -GitArgs '-c', 'core.quotepath=false', 'status', '--porcelain=v1', '-uall' 2>$null)) {
            $s = "$entry"
            if ($s.Length -lt 4) { continue }
            $path = $s.Substring(3)
            if ($path -match ' -> ') { $path = ($path -split ' -> ')[-1] }
            $path = $path.Trim().Trim('"')
            if (-not $path -or $path -like '.ai-worker-*-last.md') { continue }
            if ($path.Length -gt 200) { $path = $path.Substring(0, 197) + '...' }
            try { Add-AiToolActivity -RunId $taskRunId -Ai 'codex' -Category 'write' -Tool 'file_change' -Target $path -Detail 'inferred from diff' -AgentRole $agentRole -Model $model } catch { }
        }
    }
    catch { }
}
$usage = $null
$vibeNote = $null
$servedModels = $null
$hitMaxTurns = $false
$declined = $false
if ($family -eq 'claude') {
    # stream-json: the reply and usage come from the final `result` event; without one the assistant text is kept and usage stays null.
    $reply = $res.out
    try { $sr = Get-ClaudeStreamResult -Text $res.out; $reply = $sr.Reply; $usage = $sr.Usage; $servedModels = $sr.ServedModels; $hitMaxTurns = $sr.Subtype -eq 'error_max_turns'; $declined = $sr.StopReason -eq 'refusal' } catch { }
    if ($hitMaxTurns) { $reply = "[worker note: stopped at the turn limit ($maxTurns turns); the work may be unfinished, check the diff]`n`n$reply" }
    elseif ($declined) { $reply = "[worker note: the model's safety filter stopped the answer; the work may be unfinished, check the diff]`n`n$reply" }
    Set-Content -LiteralPath $lastFile -Value $reply -Encoding UTF8
}
elseif ($family -eq 'vibe') {
    # --output json: the answer is a string field of the object when there is one (names unconfirmed), else the raw text. Usage and cost come from export.json.
    # vibe writes "Tool call denied: <tool> (needs approval, ...)" lines to stderr (merged into the output here): count them and keep them out of the JSON.
    $outLines = @(([string]$res.out) -split "`r?`n")
    $deniedLines = @($outLines | Where-Object { $_ -match '^Tool call denied: ' })
    $body = ($outLines | Where-Object { $_ -notmatch '^Tool call denied: ' }) -join "`n"
    $reply = $body
    try {
        $parsed = $body | ConvertFrom-Json -ErrorAction Stop
        if ($parsed -is [array]) {
            # The real output is a list of journal entries; the answer is the text of the last assistant message.
            $last = @($parsed | Where-Object { $_.PSObject.Properties['type'] -and $_.type -eq 'message' -and $_.PSObject.Properties['role'] -and $_.role -eq 'assistant' }) | Select-Object -Last 1
            if ($last -and $last.PSObject.Properties['content']) {
                $txt = (@($last.content) | Where-Object { $_.PSObject.Properties['text'] -and $_.text } | ForEach-Object { [string]$_.text }) -join "`n"
                if ($txt) { $reply = $txt }
            }
        }
        else {
            foreach ($n in 'response', 'result', 'text', 'content', 'message') { if ($parsed.PSObject.Properties[$n] -and $parsed.$n -is [string] -and $parsed.$n) { $reply = [string]$parsed.$n; break } }
        }
    }
    catch { }
    $exportPath = Join-Path $vibeDir 'export.json'
    $notes = @()
    if (Test-Path -LiteralPath $exportPath) {
        try {
            $exp = Get-Content -Raw -Encoding UTF8 -LiteralPath $exportPath | ConvertFrom-Json -ErrorAction Stop
            $o = if ($exp.PSObject.Properties['outcome'] -and $exp.outcome) { "outcome=$($exp.outcome)" } else { $null }
            $s = if ($exp.PSObject.Properties['stop_reason'] -and $exp.stop_reason) { "stop_reason=$($exp.stop_reason)" } else { $null }
            $e = if ($exp.PSObject.Properties['error'] -and $exp.error) { "error=$($exp.error)" } else { $null }
            $notes += @($o, $s, $e | Where-Object { $_ })
        }
        catch { }
    }
    if ($deniedLines.Count -gt 0) {
        # "rejected", not "denied": Out-Result marks an error containing the latter as a gateway block.
        $names = ($deniedLines | ForEach-Object { if ($_ -match '^Tool call denied: (\S+)') { $Matches[1] } } | Group-Object | ForEach-Object { "$($_.Name) x$($_.Count)" }) -join ', '
        $notes += "$($deniedLines.Count) tool call(s) rejected because the headless run cannot approve them ($names)"
    }
    if ($notes.Count -gt 0) { $vibeNote = $notes -join '; ' }
    if ($deniedLines.Count -gt 0) { $reply = "[worker note: $vibeNote]`n`n$reply" }
    Set-Content -LiteralPath $lastFile -Value $reply -Encoding UTF8
    $usage = Get-VibeExportUsage -Path $exportPath
    Remove-Item -LiteralPath $vibeDir -Force -ErrorAction SilentlyContinue -Recurse
}
elseif ($family -eq 'agy') {
    $reply = $res.out
    try {
        $parsed = $res.out | ConvertFrom-Json
        if ($null -ne $parsed.response) { $reply = [string]$parsed.response }
    }
    catch { }
    Set-Content -LiteralPath $lastFile -Value $reply -Encoding UTF8
}
elseif ($family -eq 'cursor') {
    # --output-format json: one `result` object; usage uses camelCase names (cacheReadTokens = cached input).
    $reply = $res.out
    try {
        $parsed = @($res.out -split "`n" | Where-Object { $_.TrimStart().StartsWith('{') } | ForEach-Object { $_ | ConvertFrom-Json -ErrorAction Stop } |
                Where-Object { $_.PSObject.Properties['type'] -and $_.type -eq 'result' }) | Select-Object -Last 1
        if ($parsed) {
            if ($null -ne $parsed.result) { $reply = [string]$parsed.result }
            $u = $parsed.usage
            if ($u -and $null -ne $u.inputTokens -and $null -ne $u.outputTokens) {
                $usage = ConvertTo-UsageRecordOrNull @{ inputTokens = $u.inputTokens; outputTokens = $u.outputTokens; cachedInputTokens = $(if ($null -ne $u.cacheReadTokens) { $u.cacheReadTokens } else { 0 }); cacheWriteTokens = $u.cacheWriteTokens }
            }
        }
    }
    catch { }
    Set-Content -LiteralPath $lastFile -Value $reply -Encoding UTF8
}
elseif ($family -eq 'copilot') {
    Set-Content -LiteralPath $lastFile -Value $res.out -Encoding UTF8   # -s: the reply only, plain text
}
elseif ($family -eq 'opencode') {
    # --format json: one event per line; the reply is the text of the `text` events, usage the sum of the `step_finish` tokens.
    $reply = $res.out
    $texts = @(); $in = 0; $outTok = 0; $cRead = 0; $cWrite = 0; $steps = 0
    foreach ($line in ($res.out -split "`r?`n")) {
        if (-not $line.StartsWith('{')) { continue }
        try { $ev = $line | ConvertFrom-Json -ErrorAction Stop } catch { continue }
        if ($ev.type -eq 'text' -and $null -ne $ev.part.text) { $texts += [string]$ev.part.text }
        elseif ($ev.type -eq 'step_finish' -and $ev.part.tokens) {
            $t = $ev.part.tokens; $steps++
            $in += [long]$t.input; $outTok += [long]$t.output + [long]$t.reasoning
            if ($t.cache) { $cRead += [long]$t.cache.read; $cWrite += [long]$t.cache.write }
        }
    }
    if ($texts.Count) { $reply = $texts -join "`n" }
    if ($steps) { $usage = ConvertTo-UsageRecordOrNull @{ inputTokens = $in; outputTokens = $outTok; cachedInputTokens = $cRead; cacheWriteTokens = $cWrite } }
    Set-Content -LiteralPath $lastFile -Value $reply -Encoding UTF8
}
$diff = $null
try { $diff = (Invoke-GatedGit -Root $wt -GitArgs 'diff', '--stat', 'HEAD' 2>$null) -join "`n" } catch { $diff = "diff unavailable: $($_.Exception.Message)" }   # git can fail without a console when run in the background
if ($isCodex) { $usage = ConvertTo-UsageRecordOrNull $res.codexUsage }
$workerOk = $res.exit -eq 0 -and -not $hitMaxTurns -and -not $declined
$failText = if ($hitMaxTurns) { "stopped at the turn limit ($maxTurns turns): partial work, check diffStat and lastMessageFile" }
elseif ($declined) { "stopped by the model's safety filter: do not resend the same brief to this model; check diffStat and lastMessageFile" }
elseif ($res.exit -ne 0) { 'CLI exited non-zero, see lastMessageFile' + $(if ($vibeNote) { " ($vibeNote)" } else { '' }) } else { $null }
$auditError = if ($hitMaxTurns) { 'max-turns' } elseif ($declined) { 'model-declined' } elseif ($res.exit -ne 0) { 'cli-exit-nonzero' } else { $null }
Write-WorkerAudit $workerOk $res.exit $sw.ElapsedMilliseconds $auditError $brief $usage
Out-Result $workerOk $res.exit $sw.ElapsedMilliseconds $lastFile $diff $failText
