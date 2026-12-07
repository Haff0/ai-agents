# PreToolUse hook of the C# formatting rule (ai/rules/csharpier.md, pack dotnet): the formatter is never run directly,
# because it reformats whole files and bloats the diff. Run ai/tools/Format-ChangedCSharp.ps1 instead, which keeps only the
# blocks that touch changed lines.
# - shell tools: BLOCKS a command that starts "csharpier format" (also as dotnet csharpier, dotnet tool run, dotnet-csharpier)
# A command that only mentions the text, such as a search for it, is not blocked. The script runs the formatter itself; this
# hook sees only what the agent types.
# A failure of the hook itself never blocks. Dot-source to get the functions (tests); run directly as a hook.
# Keep compatible with Windows PowerShell 5.1.

$script:ShellTools = @('Bash', 'PowerShell', 'Monitor', 'mcp__terminal__run_in_terminal')
# A command starts after a separator, or after -Command/-c of a nested shell.
$script:StartsOf = '(?:^|[;&|(\r\n]\s*|-(?:c|Command)\s+["'']\s*)'
$script:DirectFormat = "(?i)$script:StartsOf(?:&\s*)?(?:[`"']?[^\s`"']*[/\\])?(?:dotnet(?:\.exe)?\s+(?:tool\s+run\s+)?)?(?:dotnet-)?csharpier(?:\.exe)?[`"']?(?:\s+-\S+)*\s+format(?![\w-])"
$script:Help = 'Run ai/tools/Format-ChangedCSharp.ps1 <file or folder> instead (ai/rules/csharpier.md).'

function Test-DirectFormatCommand {
    param([string]$Command)
    return [bool]($Command -match $script:DirectFormat)
}

# Processes one hook payload. Returns @{ ExitCode; StdOut; StdErr }.
function Invoke-FormatGuard {
    param([string]$RawJson)
    $result = @{ ExitCode = 0; StdOut = ''; StdErr = '' }
    try {
        $payload = $RawJson.TrimStart([char]0xFEFF) | ConvertFrom-Json
        if ($script:ShellTools -contains [string]$payload.tool_name -and (Test-DirectFormatCommand ([string]$payload.tool_input.command))) {
            $result.ExitCode = 2
            $result.StdErr = "[format-guard] BLOCKED - the formatter must not run directly: it reformats whole files. $script:Help"
        }
    }
    catch {
        $result.ExitCode = 1
        $result.StdErr = "[format-guard] hook failed, call not blocked: $($_.Exception.Message)"
    }
    return $result
}

if ($MyInvocation.InvocationName -ne '.') {
    $r = Invoke-FormatGuard -RawJson ([Console]::In.ReadToEnd())
    if ($r.StdErr) { [Console]::Error.WriteLine($r.StdErr) }
    exit $r.ExitCode
}
