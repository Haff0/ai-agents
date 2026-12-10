# The one PreToolUse hook registered for Claude Code (.claude/settings.json). It runs the database guard, the git guard,
# the build guard, the search scope guard, the docs reading guard, the format guard (pack dotnet), the turn budget guard and the shell audit in one
# PowerShell process instead of one process per hook.
# - Each hook is loaded into its own module: the scripts use the same variable names with different values.
# - A guard that cannot load or run blocks the call. File edits stay possible so a broken guard can be repaired.
# - A failed audit never blocks.
# - Any block wins; otherwise the JSON answers are merged into one.
# Dot-source to get the functions; run directly as a hook to process stdin.
# Keep compatible with Windows PowerShell 5.1.

$script:CommandTools = @('Bash', 'PowerShell', 'Monitor', 'mcp__terminal__run_in_terminal')
$script:WriteTools = @('Edit', 'Write', 'NotebookEdit')
$script:SearchTools = @('Glob', 'Grep') + $script:CommandTools

# Tools = $null means every call; the database guard also checks file reads and edits.
# Advisory: a failure of the hook itself never blocks (the hook can still block a call by its verdict).
# tool-activity runs last, after the merge, with the verdict; its result is ignored.
# Optional: the file belongs to an optional pack of the kit; the hook is skipped when the file is not installed.
$script:Hooks = @(
    @{ Name = 'db-guard'; File = 'db-guard-hook.ps1'; Tools = $null; Advisory = $false
        Run = { param($raw) Invoke-DbGuard -RawJson $raw } }
    @{ Name = 'git-guard'; File = 'git-guard-hook.ps1'; Tools = $script:CommandTools; Advisory = $false
        Run = { param($raw) Invoke-GitGuard -RawJson $raw -Client claude } }
    @{ Name = 'build-guard'; File = 'build-guard-hook.ps1'; Tools = $script:CommandTools; Advisory = $false
        Run = { param($raw) Invoke-BuildGuard -RawJson $raw -Client claude } }
    @{ Name = 'search-guard'; File = 'search-guard-hook.ps1'; Tools = $script:SearchTools; Advisory = $false
        Run = { param($raw) Invoke-SearchGuard -RawJson $raw } }
    @{ Name = 'doc-read-guard'; File = 'doc-read-guard.ps1'; Tools = @('Read') + $script:SearchTools; Advisory = $true
        Run = { param($raw) Invoke-DocReadGuard -RawJson $raw } }
    @{ Name = 'format-guard'; File = 'format-guard-hook.ps1'; Tools = $script:CommandTools; Advisory = $true; Optional = $true
        Run = { param($raw) Invoke-FormatGuard -RawJson $raw } }
    @{ Name = 'budget-guard'; File = 'budget-guard-hook.ps1'; Tools = $null; Advisory = $true
        Run = { param($raw) Invoke-BudgetGuard -RawJson $raw } }
    @{ Name = 'shell-audit'; File = 'shell-audit-hook.ps1'; Tools = @('Bash', 'PowerShell'); Advisory = $true
        Run = { param($raw) Invoke-ShellAudit -RawJson $raw } }
    @{ Name = 'tool-activity'; File = 'tool-activity-hook.ps1'; Tools = $null; Advisory = $true
        Run = { param($raw, $verdict = 'allowed', $reason = '') Invoke-ToolActivityLog -RawJson $raw -Verdict $verdict -BlockReason $reason } }
)

# Empty when the payload cannot be read; every guard then runs and rejects it itself.
function Get-ToolName {
    param([string]$RawJson)
    try { return [string]($RawJson.TrimStart([char]0xFEFF) | ConvertFrom-Json).tool_name }
    catch { return '' }
}

function Select-Hook {
    param([string]$Tool)
    return @($script:Hooks | Where-Object {
            ($_.Tools -contains $Tool -or -not $_.Tools -or (-not $Tool -and -not $_.Advisory)) -and
            (-not $_.Optional -or (Test-Path -LiteralPath (Join-Path $PSScriptRoot $_.File)))
        })
}

# Returns @{ ExitCode; StdOut; StdErr }, also when the hook itself fails.
function Invoke-OneHook {
    param($Hook, [string]$RawJson, [string]$Tool, [object[]]$Extra = @())
    try {
        $path = Join-Path $PSScriptRoot $Hook.File
        $module = New-Module -ArgumentList $path -ScriptBlock { param($file) . $file; Export-ModuleMember -Function @() }
        $result = & $module $Hook.Run $RawJson @Extra
        if ($null -eq $result.ExitCode) { throw 'the hook returned no result.' }
        return $result
    }
    catch {
        $blocks = -not $Hook.Advisory -and $script:WriteTools -notcontains $Tool
        $note = if ($blocks) { ', call blocked' } else { '' }
        return @{ ExitCode = $(if ($blocks) { 2 } else { 1 }); StdOut = ''; StdErr = "[$($Hook.Name)] hook failed$($note): $($_.Exception.Message)" }
    }
}

# Merges the JSON answers (systemMessage and hookSpecificOutput) of the hooks that did not block.
function Join-HookAnswer {
    param([object[]]$Results)
    $messages = @()
    $specific = [ordered]@{}
    foreach ($json in @($Results | Where-Object { $_.StdOut } | ForEach-Object { $_.StdOut | ConvertFrom-Json })) {
        if ($json.systemMessage) { $messages += $json.systemMessage }
        if (-not $json.hookSpecificOutput) { continue }
        foreach ($property in $json.hookSpecificOutput.PSObject.Properties) { $specific[$property.Name] = $property.Value }
    }
    $answer = [ordered]@{}
    if ($specific.Count -gt 0) { $answer.hookSpecificOutput = $specific }
    if ($messages.Count -gt 0) { $answer.systemMessage = $messages -join ' ' }
    return $answer
}

function Merge-HookResult {
    param([object[]]$Results)
    $errors = @($Results | ForEach-Object { $_.StdErr } | Where-Object { $_ }) -join "`n"
    if (@($Results | Where-Object { $_.ExitCode -eq 2 }).Count -gt 0) { return @{ ExitCode = 2; StdOut = ''; StdErr = $errors } }
    $answer = Join-HookAnswer $Results
    if ($answer.Count -eq 0) { return @{ ExitCode = $(if ($errors) { 1 } else { 0 }); StdOut = ''; StdErr = $errors } }
    # Claude Code reads the JSON only on exit 0, so a failure notice must not discard an answer such as "ask".
    if ($errors) { $answer.systemMessage = (@($answer.systemMessage, $errors) | Where-Object { $_ }) -join ' ' }
    return @{ ExitCode = 0; StdOut = ($answer | ConvertTo-Json -Compress -Depth 10); StdErr = '' }
}

function Invoke-PreToolHook {
    param([string]$RawJson)
    $tool = Get-ToolName $RawJson
    $hooks = @(Select-Hook $tool)
    $guards = @($hooks | Where-Object { $_.Name -ne 'tool-activity' })
    $results = @(foreach ($hook in $guards) { Invoke-OneHook $hook $RawJson $tool })
    $outcome = Merge-HookResult $results
    # Activity is recorded with the final verdict; its result is dropped, so it can neither block nor clear a block.
    $verdict = if ($outcome.ExitCode -eq 2) { 'blocked' } else { 'allowed' }
    $reason = if ($verdict -eq 'blocked') { [string]$outcome.StdErr } else { '' }
    foreach ($hook in @($hooks | Where-Object { $_.Name -eq 'tool-activity' })) {
        $null = Invoke-OneHook $hook $RawJson $tool @($verdict, $reason)
    }
    return $outcome
}

if ($MyInvocation.InvocationName -ne '.') {
    $outcome = Invoke-PreToolHook -RawJson ([Console]::In.ReadToEnd())
    if ($outcome.StdOut) { [Console]::Out.WriteLine($outcome.StdOut) }
    if ($outcome.StdErr) { [Console]::Error.WriteLine($outcome.StdErr) }
    exit $outcome.ExitCode
}
