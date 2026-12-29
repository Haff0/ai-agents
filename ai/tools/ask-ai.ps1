# Plan 067 Phase 2: one read-only, bounded, audited way for an AI to ask another AI CLI a narrow question.
#
#   pwsh -NoProfile -File ai/tools/ask-ai.ps1 -Target codex -PromptFile <file> [-TimeoutSec 120] [-MaxOutputChars 20000]
#
# Prints exactly one JSON envelope on stdout: ok, target, durationMs, summary, truncated, error, verified.
# Exit code 0 when ok, 1 otherwise (the envelope is still printed). Rules: ai/rules/agent-usage.md.
# - Reads the capability registry (ai/agents/registry.json) and passes only its read-only flags; refuses agents
#   without a read-only mode and any registry that contains a forbidden flag.
# - -Target may also be an account defined in ai/agents/registry.local.json (git-ignored, schema registry.local.schema.json):
#   it extends a registry entry and may change only the command name and extra environment variables. Flags, read-only
#   mode and forbidden flags always come from the entry it extends. Routes and roles in that file are not read here:
#   the caller picks the next target itself (skills/agent-orchestrator).
# - Refuses to nest: AI_CALL_DEPTH >= maxCallDepth (1) is rejected; the child process gets AI_CALL_DEPTH + 1.
#   Backup for CLIs that scrub the environment: on Windows it also walks the parent processes and refuses when one of
#   them is a 'pwsh -File ...ask-ai.ps1' instance. Not detected: an ancestor that ran this script in-process, and
#   non-Windows hosts (ancestorCheck=unavailable in the audit record, the environment guard still applies).
# - Refuses prompt files under a Read deny rule of .claude/settings.json or with a sensitive name (.env, keys).
# - Masks secrets in the prompt before sending and in the answer before returning (Hide-Secret of the shell audit hook).
# - Kills the child on timeout and truncates the answer to -MaxOutputChars.
# - Appends one record (type cross-ai-call, no prompt text) to the shell audit directory for every call and refusal.
# Known limits: Codex and agy have no hook, so this log is the only record of their calls. A flag with
# verified=false in the registry was read from --help only; this script still uses it and reports verified in the envelope.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Target,
    [Parameter(Mandatory)][string]$PromptFile,
    [ValidateRange(1, 3600)][int]$TimeoutSec = 120,
    [ValidateRange(100, 200000)][int]$MaxOutputChars = 20000,
    # Tests point this at a stub registry. Production callers leave it unset.
    [string]$RegistryPath,
    # Machine overlay (accounts such as codex-work). Default: ai/agents/registry.local.json when -RegistryPath is not set.
    [string]$LocalRegistryPath,
    [string]$WorkDir,
    [string]$Model,
    [ValidateSet('', 'low', 'medium', 'high', 'xhigh', 'max')][string]$Effort,
    [string]$LiveLogFile
)
$ErrorActionPreference = 'Stop'

$script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$script:MaxPromptChars = 200000
$script:MaxArgvPromptChars = 6000
$script:Utf8 = New-Object Text.UTF8Encoding($false)
# Reuse the secret masker and the audit writer of plan 047 (dot-sourcing does not run the hook).
. (Join-Path $PSScriptRoot '..\hooks\shell-audit-hook.ps1')
. (Join-Path $PSScriptRoot 'lib\TokenUsage.ps1')
. (Join-Path $PSScriptRoot 'lib\CodexEvents.ps1')
. (Join-Path $PSScriptRoot 'lib\AiActivityHelper.ps1')

# True for a PowerShell process started as `pwsh ... -File <...>ask-ai.ps1 ...`. A process whose command line only
# mentions the script inside -Command text (a shell that launched us) is not an instance of it.
function Test-IsAskAiProcess {
    param([string]$Name, [string]$CommandLine)
    if ([string]::IsNullOrEmpty($CommandLine)) { return $false }
    if ($Name -notmatch '^(pwsh|powershell)(\.exe)?$') { return $false }
    if ($CommandLine -match '(?i)\s-(command|c|encodedcommand|e|ec)\s') { return $false }
    return ($CommandLine -match '(?i)\s-(file|f)\s+"?[^"]*ask-ai\.ps1')
}

# Walks the parent chain of this process. Status: found (Pid), clear, or unavailable (Reason).
function Find-AskAiAncestor {
    if (-not $IsWindows) { return @{ Status = 'unavailable'; Reason = 'not-windows' } }
    try {
        $procs = @{}
        foreach ($p in (Get-CimInstance -ClassName Win32_Process -Property ProcessId, ParentProcessId, Name, CommandLine, CreationDate)) {
            $procs[[int]$p.ProcessId] = $p
        }
        $self = $procs[[int]$PID]
        if (-not $self) { return @{ Status = 'unavailable'; Reason = 'self-not-found' } }
        $seen = @{}
        $seen[[int]$PID] = $true
        $childStart = $self.CreationDate
        $ppid = [int]$self.ParentProcessId
        for ($i = 0; $i -lt 32; $i++) {
            if ($ppid -le 0 -or $seen.ContainsKey($ppid)) { break }
            $seen[$ppid] = $true
            $p = $procs[$ppid]
            if (-not $p) { break }
            if ($p.CreationDate -gt $childStart) { break } # the recorded parent id was reused by a newer process
            if (Test-IsAskAiProcess -Name $p.Name -CommandLine $p.CommandLine) { return @{ Status = 'found'; Pid = $ppid } }
            $childStart = $p.CreationDate
            $ppid = [int]$p.ParentProcessId
        }
        return @{ Status = 'clear' }
    }
    catch { return @{ Status = 'unavailable'; Reason = $_.Exception.Message } }
}

function Get-CallDepth {
    $raw = $env:AI_CALL_DEPTH
    if ([string]::IsNullOrWhiteSpace($raw)) { return 0 }
    $n = 0
    if ([int]::TryParse($raw, [ref]$n) -and $n -ge 0) { return $n }
    return [int]::MaxValue # unparsable: fail closed
}

# Returns a reason string when the path must not be sent to another provider, otherwise $null.
function Get-BlockedReason {
    param([string]$FullPath)
    $leaf = [IO.Path]::GetFileName($FullPath)
    if ($leaf -match '^\.env(\..*)?$' -or $leaf -match '\.(pem|key|pfx|p12)$' -or $leaf -match '^id_(rsa|ed25519|ecdsa)') {
        return 'sensitive-file'
    }
    $rel = ([IO.Path]::GetRelativePath($script:RepoRoot, $FullPath)) -replace '\\', '/'
    if ($rel.StartsWith('../') -or $rel -eq '..' -or [IO.Path]::IsPathRooted($rel)) { return $null } # outside the repo
    $settings = Join-Path $script:RepoRoot '.claude\settings.json'
    if (-not (Test-Path -LiteralPath $settings)) { return $null }
    $json = [IO.File]::ReadAllText($settings, $script:Utf8) | ConvertFrom-Json
    foreach ($rule in @($json.permissions.deny)) {
        if ($rule -notmatch '^Read\((.+)\)$') { continue }
        $prefix = ($Matches[1] -replace '^\./', '') -replace '/?\*\*$', ''
        if ($prefix.Contains('*')) { continue }
        $prefix = $prefix.TrimEnd('/')
        if ($rel -ieq $prefix -or $rel.StartsWith($prefix + '/', [StringComparison]::OrdinalIgnoreCase)) { return 'blocked-path' }
    }
    return $null
}

# Maps a command to something CreateProcess can run. Returns $null when it is not on PATH.
function Resolve-Launcher {
    param([string]$Command, [string[]]$ArgList)
    $cmd = Get-Command $Command -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $cmd) { return $null }
    $path = $cmd.Source
    $ext = [IO.Path]::GetExtension($path).ToLowerInvariant()
    if ($ext -eq '.cmd' -or $ext -eq '.bat') {
        return @{ File = $env:ComSpec; Args = @('/d', '/s', '/c', $path) + $ArgList }
    }
    return @{ File = $path; Args = $ArgList }
}

function Invoke-Agent {
    param($Launcher, [string]$StdIn, [string]$Cwd, [int]$TimeoutSec, [int]$Depth, [hashtable]$ExtraEnv = @{}, [string]$LiveLog = '')
    $psi = New-Object Diagnostics.ProcessStartInfo
    $psi.FileName = $Launcher.File
    foreach ($a in $Launcher.Args) { [void]$psi.ArgumentList.Add([string]$a) }
    $psi.WorkingDirectory = $Cwd
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardInputEncoding = $script:Utf8
    $psi.StandardOutputEncoding = $script:Utf8
    $psi.StandardErrorEncoding = $script:Utf8
    foreach ($k in $ExtraEnv.Keys) { $psi.Environment[$k] = [string]$ExtraEnv[$k] }
    $psi.Environment['AI_CALL_DEPTH'] = [string]($Depth + 1)

    if ($LiveLog) {
        $lp = Split-Path -Parent $LiveLog
        if ($lp -and -not (Test-Path -LiteralPath $lp)) { New-Item -ItemType Directory -Force -Path $lp | Out-Null }
    }

    $sw = [Diagnostics.Stopwatch]::StartNew()
    $proc = [Diagnostics.Process]::Start($psi)
    if ($LiveLog) {
        # Pump both pipes on thread-pool threads in compiled code: a PowerShell script block has no runspace there,
        # the task faulted at once, nobody drained stdout and a chatty child (codex --json) blocked until the timeout.
        if (-not ('AskAiPipe' -as [type])) {
            Add-Type -TypeDefinition @'
public static class AskAiPipe {
    public static System.Threading.Tasks.Task<string> Pump(System.IO.StreamReader reader, string path, string tag) {
        return System.Threading.Tasks.Task.Run(() => {
            var sb = new System.Text.StringBuilder();
            var utf8 = new System.Text.UTF8Encoding(false);
            string line;
            while ((line = reader.ReadLine()) != null) {
                sb.AppendLine(line);
                try { System.IO.File.AppendAllText(path, "[" + tag + "] " + line + "\n", utf8); } catch { }
            }
            return sb.ToString();
        });
    }
}
'@
        }
        $outTask = [AskAiPipe]::Pump($proc.StandardOutput, $LiveLog, 'out')
        $errTask = [AskAiPipe]::Pump($proc.StandardError, $LiveLog, 'err')
    }
    else {
        $outTask = $proc.StandardOutput.ReadToEndAsync()
        $errTask = $proc.StandardError.ReadToEndAsync()
    }
    $timedOut = $false
    try {
        if ($null -ne $StdIn) {
            $writeTask = $proc.StandardInput.WriteAsync($StdIn)
            try { if (-not $writeTask.Wait($TimeoutSec * 1000)) { $timedOut = $true } } catch { } # child closed stdin early
        }
        try { $proc.StandardInput.Close() } catch { }
        if (-not $timedOut) {
            $remaining = [Math]::Max(1, ($TimeoutSec * 1000) - [int]$sw.ElapsedMilliseconds)
            if (-not $proc.WaitForExit($remaining)) { $timedOut = $true }
        }
    }
    finally {
        if ($timedOut -and -not $proc.HasExited) {
            try { $proc.Kill($true) } catch { }
            [void]$proc.WaitForExit(5000)
        }
    }
    [void]$outTask.Wait(5000)
    [void]$errTask.Wait(5000)
    $stdout = if ($outTask.IsCompleted) { $outTask.Result } else { '' }
    $stderr = if ($errTask.IsCompleted) { $errTask.Result } else { '' }
    $exit = if ($proc.HasExited) { $proc.ExitCode } else { $null }
    return @{ TimedOut = $timedOut; ExitCode = $exit; StdOut = $stdout; StdErr = $stderr; DurationMs = [int]$sw.ElapsedMilliseconds }
}

function Write-CallAudit {
    param($Record)
    try { Write-AuditRecord -Record $Record }
    catch { [Console]::Error.WriteLine("ask-ai: audit record not written: $($_.Exception.Message)") }
}

function Complete-Call {
    param([bool]$Ok, [string]$Summary, [bool]$Truncated, [string]$ErrorCode, $Verified, [int]$DurationMs, $Audit)
    $envelope = [ordered]@{
        ok         = $Ok
        target     = $Target
        durationMs = $DurationMs
        summary    = $Summary
        truncated  = $Truncated
        error      = $(if ($ErrorCode) { $ErrorCode } else { $null })
        verified   = $Verified
    }
    $record = [ordered]@{
        type       = 'cross-ai-call'
        ts         = (Get-Date).ToString('o')
        ai         = $(if ($env:AI_CALLER) { $env:AI_CALLER } else { 'unknown' })
        target     = $Target
        depth      = $Audit.Depth
        ok         = $Ok
        error      = $envelope.error
        exitCode   = $Audit.ExitCode
        durationMs = $DurationMs
        truncated  = $Truncated
        promptFile = $Audit.PromptFile
        promptChars = $Audit.PromptChars
        promptSha256 = $Audit.PromptSha256
        promptMasked = $Audit.PromptMasked
        ancestorCheck = $Audit.AncestorCheck
        model      = $(if ($Model) { $Model } else { $null })
        effort     = $(if ($Effort) { $Effort } else { $null })
        usage      = $Audit.Usage   # plan 082: { inputTokens, cachedInputTokens, outputTokens, totalTokens, costUsd } or $null
        servedModels = $Audit.ServedModels   # claude only: the models that really ran; $null for the other CLIs
    }
    Write-CallAudit -Record $record
    Write-GatewayActivity -Category 'invoke' -Tool 'ask-ai' -Target "$Target$(if ($Model) { "/$Model" })" -DurationMs $DurationMs -ExitCode $Audit.ExitCode -Status $(if ($Ok) { 'ok' } elseif ($ErrorCode -match 'blocked|refus|denied') { 'blocked' } else { 'error' }) -Verdict $(if (-not $Ok -and $ErrorCode -match 'blocked|refus|denied') { 'blocked' } else { 'allowed' }) -Cwd (Get-Location).Path -HintPath $PromptFile
    [Console]::Out.WriteLine(($envelope | ConvertTo-Json -Compress -Depth 4))
    if ($Ok) { exit 0 } else { exit 1 }
}

function Invoke-AskAi {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $audit = @{ Depth = (Get-CallDepth); ExitCode = $null; PromptFile = $null; PromptChars = 0; PromptSha256 = $null; PromptMasked = $false; AncestorCheck = $null; Usage = $null }
    $verified = $null
    $fail = { param([string]$code, [string]$msg)
        Complete-Call -Ok $false -Summary $msg -Truncated $false -ErrorCode $code -Verified $verified -DurationMs ([int]$watch.ElapsedMilliseconds) -Audit $audit
    }

    # 1. Nesting guard.
    if ($audit.Depth -ge 1) {
        & $fail 'depth-exceeded' "AI_CALL_DEPTH=$($env:AI_CALL_DEPTH): a cross-AI call may not start another cross-AI call."
    }
    # 1b. Backup guard when the environment variable was scrubbed on the way down.
    $ancestor = Find-AskAiAncestor
    $audit.AncestorCheck = $ancestor.Status
    if ($ancestor.Status -eq 'found') {
        & $fail 'depth-exceeded' "Ancestor process $($ancestor.Pid) is already running ask-ai.ps1: a cross-AI call may not start another cross-AI call."
    }
    if ($Target -notmatch '^[a-z0-9_-]+$') { & $fail 'unknown-target' 'Target must match ^[a-z0-9_-]+$.' }

    # 2. Registry and agent checks.
    $registry = if ($RegistryPath) { $RegistryPath } else { Join-Path $script:RepoRoot 'ai\agents\registry.json' }
    if (-not (Test-Path -LiteralPath $registry)) { & $fail 'registry-missing' "Registry not found: $registry" }
    $reg = [IO.File]::ReadAllText($registry, $script:Utf8) | ConvertFrom-Json
    $maxDepth = if ($reg.maxCallDepth) { [int]$reg.maxCallDepth } else { 1 }
    if ($audit.Depth -ge $maxDepth) { & $fail 'depth-exceeded' "Call depth $($audit.Depth) reaches maxCallDepth $maxDepth." }
    # 2b. Machine overlay: a target (an account) may extend a registry entry and change only how it is launched.
    $localTarget = $null
    $localFile = if ($LocalRegistryPath) { $LocalRegistryPath } elseif (-not $RegistryPath) { Join-Path $script:RepoRoot 'ai\agents\registry.local.json' } else { $null }
    if ($localFile -and (Test-Path -LiteralPath $localFile)) {
        $local = [IO.File]::ReadAllText($localFile, $script:Utf8) | ConvertFrom-Json
        $lp = if ($local.targets) { $local.targets.PSObject.Properties[$Target] } else { $null }
        if ($lp) { $localTarget = $lp.Value }
    }
    $baseName = if ($localTarget -and $localTarget.extends) { [string]$localTarget.extends } else { $Target }
    $prop = $reg.agents.PSObject.Properties[$baseName]
    if (-not $prop) { & $fail 'unknown-target' "Target '$Target' is not in the registry." }
    $agent = $prop.Value
    $extraEnv = @{}
    if ($localTarget) {
        # Only launch facts come from the machine file. Read-only mode, output and forbidden flags always come from the registry entry it extends.
        $agent = $agent.PSObject.Copy()
        if ($localTarget.command) {
            if ([string]$localTarget.command -notmatch '^[A-Za-z0-9_.-]+$') { & $fail 'invalid-local-target' "registry.local.json: command of '$Target' must be a bare executable name." }
            $agent.command = [string]$localTarget.command
        }
        if ($localTarget.env) {
            foreach ($e in $localTarget.env.PSObject.Properties) {
                if ($e.Name -notmatch '^[A-Za-z_][A-Za-z0-9_]*$' -or @('AI_CALL_DEPTH', 'AI_CALLER', 'PATH') -contains $e.Name) {
                    & $fail 'invalid-local-target' "registry.local.json: env name '$($e.Name)' of '$Target' is not allowed."
                }
                $extraEnv[$e.Name] = [string]$e.Value
            }
        }
    }
    $verified = [bool]$agent.verified

    # Filter $null: a missing JSON property would otherwise become a one-element array holding $null.
    $readOnly = @($agent.readOnlyFlags | Where-Object { $null -ne $_ })
    if ($readOnly.Count -eq 0) { & $fail 'no-read-only-mode' "Registry has no read-only flags for '$Target'; refusing to call it." }
    $base = @($agent.nonInteractive | Where-Object { $null -ne $_ }) + $readOnly
    $outputFlags = @($agent.outputFlags | Where-Object { $null -ne $_ })
    $padded = ' ' + ((@($base) + $outputFlags) -join ' ') + ' '
    foreach ($f in @($agent.forbiddenFlags | Where-Object { $null -ne $_ })) {
        if ($padded.Contains(' ' + $f + ' ')) { & $fail 'forbidden-flag' "Registry for '$Target' contains forbidden flag '$f'." }
    }

    # 3. Prompt file: path rules first, then existence, size and masking.
    $full = [IO.Path]::GetFullPath($PromptFile, (Get-Location).Path)
    $audit.PromptFile = $(if ($full.StartsWith($script:RepoRoot, [StringComparison]::OrdinalIgnoreCase)) { ([IO.Path]::GetRelativePath($script:RepoRoot, $full)) -replace '\\', '/' } else { [IO.Path]::GetFileName($full) })
    $blocked = Get-BlockedReason -FullPath $full
    if ($blocked) { & $fail $blocked 'The prompt file is on the blocked list and is not sent to another AI.' }
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { & $fail 'prompt-missing' 'Prompt file not found.' }
    $raw = [IO.File]::ReadAllText($full, $script:Utf8)
    if ($raw.Length -gt $script:MaxPromptChars) { & $fail 'prompt-too-large' "Prompt exceeds $($script:MaxPromptChars) characters." }
    if ([string]::IsNullOrWhiteSpace($raw)) { & $fail 'prompt-empty' 'Prompt file is empty.' }
    $prompt = Hide-Secret $raw
    $audit.PromptChars = $prompt.Length
    $audit.PromptMasked = ($prompt -ne $raw)
    $sha = [Security.Cryptography.SHA256]::Create()
    $audit.PromptSha256 = ([BitConverter]::ToString($sha.ComputeHash($script:Utf8.GetBytes($prompt))) -replace '-', '').ToLowerInvariant()

    # 4. Build the command line.
    if ($Model -and $Model -notmatch '^[A-Za-z0-9][A-Za-z0-9._:/-]*$') {
        & $fail 'invalid-model' "Model id '$Model' contains unsupported characters."
    }
    $extraFlags = @()
    if ($Model) {
        if ($baseName -eq 'codex') { $extraFlags += @('-m', $Model) }
        elseif ($baseName -in 'claude', 'agy', 'vibe') { $extraFlags += @('--model', $Model) }
    }
    if ($Effort) {
        if ($baseName -eq 'codex') { $extraFlags += @('-c', "model_reasoning_effort=`"$Effort`"") }
        elseif ($baseName -in 'claude', 'agy') { $extraFlags += @('--effort', $Effort) }
        elseif ($baseName -eq 'vibe') { $extraFlags += @('--thinking', $Effort) }
    }
    $argList = @($base) + $extraFlags
    # Plan 082: token-saving flags are registry data (leanFlags.readOnly); an entry without them is called as before.
    $lean = if ($agent.PSObject.Properties['leanFlags'] -and $agent.leanFlags.PSObject.Properties['readOnly']) { @($agent.leanFlags.readOnly | Where-Object { $null -ne $_ }) } else { @() }
    $argList += $lean
    $tmpFile = $null
    foreach ($flag in $outputFlags) {
        $argList += $flag
        if ($flag -eq '--output-last-message') {
            $tmpFile = Join-Path ([IO.Path]::GetTempPath()) ('ask-ai-' + [guid]::NewGuid().ToString('N') + '.txt')
            $argList += $tmpFile
        }
    }
    $stdin = $null
    if ($agent.promptViaStdin -eq $true) { $stdin = $prompt }
    else {
        if ($prompt.Length -gt $script:MaxArgvPromptChars) {
            & $fail 'prompt-too-long-for-argv' "Registry does not confirm stdin for '$Target' and the prompt is over $($script:MaxArgvPromptChars) characters."
        }
        $argList += $(if ($prompt.StartsWith('-')) { ' ' + $prompt } else { $prompt })
    }
    $launcher = Resolve-Launcher -Command ([string]$agent.command) -ArgList $argList
    if (-not $launcher) { & $fail 'not-installed' "'$($agent.command)' was not found on PATH." }
    $cwd = if ($WorkDir) { $WorkDir } else { $script:RepoRoot }
    if ($baseName -like 'codex*' -and $IsWindows -and $env:USERPROFILE) {
        # Same fix as Invoke-AiWorker.ps1: the codex Windows sandbox cannot start a per-user pwsh.exe (under the user
        # profile), so its shell commands fail with "access denied". Hide those PATH entries from codex only.
        $userRoot = $env:USERPROFILE.TrimEnd('\') + '\'
        $all = @($env:PATH -split ';' | Where-Object { $_ })
        $kept = @($all | Where-Object { -not ($_.StartsWith($userRoot, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath (Join-Path $_ 'pwsh.exe'))) })
        if ($kept.Count -lt $all.Count) { $extraEnv['PATH'] = $kept -join ';' }
    }

    # 5. Run, then collect and clean the answer.
    try {
        $r = Invoke-Agent -Launcher $launcher -StdIn $stdin -Cwd $cwd -TimeoutSec $TimeoutSec -Depth $audit.Depth -ExtraEnv $extraEnv -LiveLog $LiveLogFile
        $audit.ExitCode = $r.ExitCode
        $body = $r.StdOut
        if ($baseName -eq 'codex' -and $outputFlags -contains '--json') {
            # codex --json prints JSONL events; the answer comes from --output-last-message, the token numbers from turn.completed.
            try {
                $cState = New-CodexEventState
                foreach ($l in ($r.StdOut -split "`r?`n")) { $null = ConvertFrom-CodexEventLine -Line $l -State $cState }
                $audit.Usage = Get-CodexStateUsage -State $cState
            }
            catch { $audit.Usage = $null }
        }
        if ($tmpFile -and (Test-Path -LiteralPath $tmpFile)) { $body = [IO.File]::ReadAllText($tmpFile, $script:Utf8) }
        elseif ($outputFlags -contains 'json') {
            # opencode prints one JSON event per line; the answer is the text of the 'text' events.
            $texts = @()
            foreach ($line in ($r.StdOut -split "`r?`n")) {
                if (-not $line.StartsWith('{')) { continue }
                try { $ev = $line | ConvertFrom-Json } catch { continue }
                if ($ev.type -eq 'text' -and $null -ne $ev.part -and $null -ne $ev.part.text) { $texts += [string]$ev.part.text }
            }
            if ($texts.Count -gt 0) { $body = ($texts -join "`n") }
            else { try {
                $j = $r.StdOut | ConvertFrom-Json
                $facts = Get-ClaudeRunFacts -Json $j
                $audit.StopReason = $facts.StopReason; $audit.ServedModels = $facts.ServedModels
                if ($null -ne $j.result) { $body = [string]$j.result; $audit.Usage = Get-ClaudeJsonUsage -Json $j }   # claude, cursor-agent (usage: plan 082; $null when the object has none)
                elseif ($j.subtype -eq 'error_max_turns') { $body = 'Stopped at the --max-turns limit (registry leanFlags.readOnly) before a final answer; narrow the question.'; $audit.Usage = Get-ClaudeJsonUsage -Json $j }  # claude
                elseif ($null -ne $j.response) { $body = [string]$j.response }  # agy
                else { foreach ($k in 'text', 'content', 'message') { if ($j.$k -is [string] -and $j.$k) { $body = $j.$k; break } } }  # vibe: string reply field
            }
            catch { } } # keep the raw stdout
        }
    }
    finally {
        if ($tmpFile -and (Test-Path -LiteralPath $tmpFile)) { Remove-Item -LiteralPath $tmpFile -Force -ErrorAction SilentlyContinue }
    }

    if ($r.TimedOut) {
        Complete-Call -Ok $false -Summary "No answer within $TimeoutSec s; the process was stopped." -Truncated $false -ErrorCode 'timeout' -Verified $verified -DurationMs $r.DurationMs -Audit $audit
    }
    if ($r.ExitCode -ne 0) {
        $tail = Hide-Secret (($r.StdErr, $body) -join "`n").Trim()
        if ($tail.Length -gt 2000) { $tail = $tail.Substring($tail.Length - 2000) }
        Complete-Call -Ok $false -Summary $tail -Truncated $false -ErrorCode ("exit-" + $r.ExitCode) -Verified $verified -DurationMs $r.DurationMs -Audit $audit
    }
    if ($audit.StopReason -eq 'refusal') {
        Complete-Call -Ok $false -Summary "The model's safety filter stopped the answer. Do not resend the same prompt to this model." -Truncated $false -ErrorCode 'model-declined' -Verified $verified -DurationMs $r.DurationMs -Audit $audit
    }
    $summary = (Hide-Secret $body).Trim()
    if ($summary.Length -eq 0) {
        # Some CLIs exit 0 with no text when a tool was denied in headless mode (agy); that is not an answer.
        $why = (Hide-Secret ([string]$r.StdErr)).Trim()
        if ($why.Length -gt 1000) { $why = $why.Substring(0, 1000) }
        Complete-Call -Ok $false -Summary $(if ($why) { $why } else { 'The CLI returned no text.' }) -Truncated $false -ErrorCode 'empty-answer' -Verified $verified -DurationMs $r.DurationMs -Audit $audit
    }
    $truncated = $false
    if ($summary.Length -gt $MaxOutputChars) { $summary = $summary.Substring(0, $MaxOutputChars); $truncated = $true }
    Complete-Call -Ok $true -Summary $summary -Truncated $truncated -ErrorCode $null -Verified $verified -DurationMs $r.DurationMs -Audit $audit
}

try { Invoke-AskAi }
catch {
    # Any unexpected failure still yields an envelope so callers never parse a stack trace.
    $envelope = [ordered]@{ ok = $false; target = $Target; durationMs = 0; summary = (Hide-Secret $_.Exception.Message); truncated = $false; error = 'internal-error'; verified = $null }
    Write-CallAudit -Record ([ordered]@{ type = 'cross-ai-call'; ts = (Get-Date).ToString('o'); ai = $(if ($env:AI_CALLER) { $env:AI_CALLER } else { 'unknown' }); target = $Target; ok = $false; error = 'internal-error' })
    Write-GatewayActivity -Category 'invoke' -Tool 'ask-ai' -Target "$Target$(if ($Model) { "/$Model" })" -Status 'error' -Cwd (Get-Location).Path -HintPath $PromptFile
    [Console]::Out.WriteLine(($envelope | ConvertTo-Json -Compress -Depth 4))
    exit 1
}
