# Plan 047: PreToolUse hook that audits every shell command Claude runs.
# - appends one JSONL record per command to %LOCALAPPDATA%\AITool\audit\YYYY-MM-DD.jsonl (override dir: AI_SHELL_AUDIT_DIR)
# - warns (never blocks) when the command matches a pattern in ai/rules/shell-policy.json
# - secrets are masked before anything is written
# Exit 0 always on the normal path; an internal failure exits 1 (non-blocking notice, the command still runs).
# Dot-source to get the functions (tests); run directly as a hook to process stdin.

$script:Mask = '[REDACTED]'
$script:RegexTimeout = [TimeSpan]::FromMilliseconds(200)

function Get-AuditDir {
    if ($env:AI_SHELL_AUDIT_DIR) { return $env:AI_SHELL_AUDIT_DIR }
    return (Join-Path $env:LOCALAPPDATA 'AITool\audit')
}

# Originally ported from the AI-Tool-Management app (SecretTextRules.cs `Known`, plan 022). That source is no longer in this repo, so this list is now the only copy; keep it in step with ai/tools/wezterm/tests/Test-ShellAuditHook.ps1.
# Each entry: Id, Pattern, and whether the pattern has a named group `value` (only that group is masked).
$script:SecretRules = @(
    @{ Id = 'private-key'; Value = $false; Pattern = '-----BEGIN [A-Z0-9 ]*PRIVATE KEY(?: BLOCK)?-----[\s\S]*?(?:-----END [A-Z0-9 ]*PRIVATE KEY(?: BLOCK)?-----|\z)' }
    @{ Id = 'aws-access-key'; Value = $false; Pattern = '\b(?:AKIA|ASIA)[0-9A-Z]{16}\b' }
    @{ Id = 'openai-key'; Value = $false; Pattern = '\bsk-(?:proj-|live-|test-|ant-)?[A-Za-z0-9_\-]{16,}' }
    @{ Id = 'google-api-key'; Value = $false; Pattern = '\bAIza[0-9A-Za-z_\-]{20,}' }
    @{ Id = 'github-token'; Value = $false; Pattern = '\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{40,})' }
    @{ Id = 'gitlab-token'; Value = $false; Pattern = '\bglpat-[A-Za-z0-9_\-]{20,}' }
    @{ Id = 'slack-token'; Value = $false; Pattern = '\bxox[abprs]-[A-Za-z0-9\-]{10,}' }
    @{ Id = 'jwt'; Value = $false; Pattern = '\beyJ[A-Za-z0-9_\-]{10,}\.eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}' }
    @{ Id = 'bearer-token'; Value = $true; Pattern = '(?i)\bbearer\s+(?<value>[A-Za-z0-9._~+/=\-]{12,})' }
    @{ Id = 'url-credentials'; Value = $true; Pattern = '\b[A-Za-z][A-Za-z0-9+.\-]*://[^/\s:@"''<>]+:(?<value>[^/\s:@"''<>]{3,})@' }
    @{ Id = 'connection-password'; Value = $true; Pattern = '(?i)\b(?:password|passwd|pwd|token|secret|api[_\-]?key|access[_\-]?token|refresh[_\-]?token|client[_\-]?secret|auth[_\-]?token)(?:\\?["''])?\s*[:=]\s*(?:\\?["''])?(?<value>[^\s"''\\,;{}<>$]{4,})' }
)

function Hide-Secret {
    param([string]$Text)
    if ([string]::IsNullOrEmpty($Text)) { return $Text }
    foreach ($rule in $script:SecretRules) {
        $rx = New-Object Text.RegularExpressions.Regex($rule.Pattern, 'CultureInvariant', $script:RegexTimeout)
        $mask = $script:Mask
        $evaluator = [Text.RegularExpressions.MatchEvaluator] {
            param($m)
            $g = $m.Groups['value']
            if ($g.Success) {
                return $m.Value.Substring(0, $g.Index - $m.Index) + $mask + $m.Value.Substring($g.Index - $m.Index + $g.Length)
            }
            return $mask
        }
        try { $Text = $rx.Replace($Text, $evaluator) }
        catch [Text.RegularExpressions.RegexMatchTimeoutException] { return $mask }
    }
    return $Text
}

function Get-ShellPolicy {
    $path = Join-Path $PSScriptRoot '..\rules\shell-policy.json'
    return (Get-Content -LiteralPath $path -Raw | ConvertFrom-Json)
}

# Returns the policy patterns the command matches (empty array when none).
function Test-ShellPolicy {
    param([string]$Command, $Policy)
    $hits = @()
    foreach ($p in $Policy.patterns) {
        try {
            $rx = New-Object Text.RegularExpressions.Regex($p.regex, 'CultureInvariant', $script:RegexTimeout)
            if ($rx.IsMatch($Command)) { $hits += $p }
        }
        catch [Text.RegularExpressions.RegexMatchTimeoutException] { $hits += $p }
    }
    return , $hits
}

function Write-AuditRecord {
    param($Record)
    $dir = Get-AuditDir
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $file = Join-Path $dir ((Get-Date).ToString('yyyy-MM-dd') + '.jsonl')
    $line = ($Record | ConvertTo-Json -Compress -Depth 6) + "`n"
    # Append with FileShare.ReadWrite so parallel hooks and the viewer do not collide.
    $fs = New-Object IO.FileStream($file, [IO.FileMode]::Append, [IO.FileAccess]::Write, [IO.FileShare]::ReadWrite)
    try {
        $bytes = (New-Object Text.UTF8Encoding($false)).GetBytes($line)
        $fs.Write($bytes, 0, $bytes.Length)
    }
    finally { $fs.Dispose() }
}

# Processes one hook payload. Returns @{ ExitCode; StdOut; StdErr }.
function Invoke-ShellAudit {
    param([string]$RawJson)
    $result = @{ ExitCode = 0; StdOut = ''; StdErr = '' }
    $p = $RawJson | ConvertFrom-Json
    $command = [string]$p.tool_input.command
    if ([string]::IsNullOrWhiteSpace($command)) { return $result }

    $policy = Get-ShellPolicy
    $hits = Test-ShellPolicy -Command $command -Policy $policy
    $decision = if ($hits.Count -gt 0) { 'warned' } else { 'allowed' }

    $stored = Hide-Secret $command
    if ($stored.Length -gt 20000) { $stored = $stored.Substring(0, 20000) + '...[truncated]' }

    $record = [ordered]@{
        type        = 'command'
        ts          = (Get-Date).ToString('o')
        ai          = 'claude'
        session_id  = $p.session_id
        tool_use_id = $p.tool_use_id
        tool        = $p.tool_name
        cwd         = $p.cwd
        command     = $stored
        decision    = $decision
        rules       = @($hits | ForEach-Object { $_.id })
        routed      = $false
        command_id  = $null
    }

    $output = [ordered]@{}
    $messages = @()
    if ($hits.Count -gt 0) {
        $messages += '[shell-policy] warning, command still runs: ' + (($hits | ForEach-Object { "$($_.id) ($($_.reason))" }) -join '; ')
    }

    # Routing is opt-in per Claude launch (AI_SHELL_ROUTE=1) and only for the tools listed in the policy.
    $routeOn = ($env:AI_SHELL_ROUTE -eq '1') -and (@($policy.routing.tools) -contains $p.tool_name)
    if ($routeOn) {
        $route = Get-RoutedInput -Payload $p -Policy $policy -Preview (Hide-Secret ($command -replace '\s*[\r\n]+\s*', ' ; '))
        switch ($route.Status) {
            'pane-missing' {
                $record.decision = 'blocked'
                $record.rules += 'pane-missing'
                Write-AuditRecord $record
                $result.ExitCode = 2
                $result.StdErr = 'AI-SHELL pane not found, so the command was not run (routing is on: AI_SHELL_ROUTE=1). ' +
                "Reopen the pane with: & '$(Join-Path $PSScriptRoot '..\tools\wezterm\session.ps1')'"
                return $result
            }
            'routed' {
                $record.routed = $true
                $record.command_id = $route.CommandId
                $output.hookSpecificOutput = [ordered]@{ hookEventName = 'PreToolUse'; updatedInput = $route.UpdatedInput }
            }
            default {
                $record.rules += "not-routed:$($route.Status)"
                $messages += "[ai-shell] command not routed to AI-SHELL ($($route.Status)); it runs in the normal shell."
            }
        }
    }
    Write-AuditRecord $record

    if ($messages.Count -gt 0) { $output.systemMessage = ($messages -join ' ') }
    if ($output.Count -gt 0) { $result.StdOut = ($output | ConvertTo-Json -Compress -Depth 6) }
    return $result
}

# Builds the rewritten tool input that sends the command to the AI-SHELL pane (see Invoke-InAiShell.ps1).
# No permissionDecision is emitted on purpose: "allow" together with updatedInput bypassed deny rules in the
# Phase 0 test, so the normal permission flow must stay in charge.
function Get-RoutedInput {
    param($Payload, $Policy, [string]$Preview)
    $command = [string]$Payload.tool_input.command
    if ($Payload.tool_input.run_in_background -eq $true) { return @{ Status = 'background' } }

    . (Join-Path $PSScriptRoot '..\tools\wezterm\session.ps1')
    $pane = Get-AiShellPane
    if (-not $pane) { return @{ Status = 'pane-missing' } }

    $commandId = [guid]::NewGuid().ToString('N').Substring(0, 8)
    $b64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($command))
    $timeout = [int]$Policy.routing.timeoutSeconds
    if ($Payload.tool_input.timeout) { $timeout = [Math]::Max(5, [int]([int]$Payload.tool_input.timeout / 1000)) }
    $forwarder = (Resolve-Path (Join-Path $PSScriptRoot '..\tools\wezterm\Invoke-InAiShell.ps1')).Path
    $q = { param($s) "'" + ([string]$s).Replace("'", "''") + "'" }
    if ($Preview.Length -gt 160) { $Preview = $Preview.Substring(0, 160) + '...' }
    $routed = "& $(& $q $forwarder) -PaneId $($pane.pane_id) -CommandId $commandId -Cwd $(& $q $Payload.cwd) " +
    "-TimeoutSec $timeout -MaxOutputChars $([int]$Policy.routing.maxOutputChars) " +
    "-SessionId $(& $q $Payload.session_id) -ToolUseId $(& $q $Payload.tool_use_id) -EncodedCommand $(& $q $b64) # $Preview"
    if ($routed.Length -gt 30000) { return @{ Status = 'too-long' } }

    $updated = [ordered]@{}
    foreach ($prop in $Payload.tool_input.PSObject.Properties) { $updated[$prop.Name] = $prop.Value }
    $updated['command'] = $routed
    return @{ Status = 'routed'; CommandId = $commandId; UpdatedInput = $updated }
}

if ($MyInvocation.InvocationName -ne '.') {
    try {
        $r = Invoke-ShellAudit -RawJson ([Console]::In.ReadToEnd())
        if ($r.StdOut) { [Console]::Out.WriteLine($r.StdOut) }
        if ($r.StdErr) { [Console]::Error.WriteLine($r.StdErr) }
        exit $r.ExitCode
    }
    catch {
        [Console]::Error.WriteLine("shell-audit-hook failed: $($_.Exception.Message)")
        exit 1
    }
}
