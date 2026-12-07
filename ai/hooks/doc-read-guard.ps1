# PreToolUse hook of the docs reading rule (ai/rules/docs-reading.md): read the docs dir (paths.docsDir in
# ai/project.json) selectively. Blocks (exit 2, message on stderr so the agent can self-correct):
#   - Read of a docs file larger than 40 KB without offset/limit
#   - Grep rooted at the docs dir, plansDir or planTasksDir with no glob/type narrowing
#   - Grep/Glob, or a shell search/read command, aimed at a folder that is closed for reading
#   - shell commands that cat/Get-Content a docs wildcard
# The closed folders are the Read(./<folder>/**) entries of permissions.deny in .claude/settings.json that sit under the
# docs dir, so lifting a deny rule lifts this check as well. A search that starts above a closed folder is not checked.
# A failure of the hook itself never blocks. Dot-source to get the functions (tests); run directly as a hook.
# Keep compatible with Windows PowerShell 5.1.

$script:ShellTools = @('Bash', 'PowerShell', 'Monitor', 'mcp__terminal__run_in_terminal')
$script:MaxBytes = 40KB
# Commands that read, search or list files. A word counts only when it stands alone (not inside a name or an option).
$script:ReaderWords = '(?<![\w.-])(?:rg|grep|egrep|fgrep|findstr|sls|Select-String|Get-ChildItem|gci|ls|dir|find|fd|tree|cat|type|gc|Get-Content|head|tail|less|more)(?![\w.-])'

function Get-DocGuardConfig {
    param([string]$Root = (Join-Path $PSScriptRoot '..\..'))
    $rootPath = ([IO.Path]::GetFullPath($Root) -replace '\\', '/').TrimEnd('/')
    $project = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $Root 'ai/project.json') | ConvertFrom-Json
    $clean = { param($p) ([string]$p -replace '\\', '/').Trim('/') }
    $docs = & $clean $project.paths.docsDir
    if (-not $docs) { throw 'ai/project.json has no paths.docsDir.' }
    # Roots too broad to Grep without a filter: the docs dir plus the plans and plan-tasks dirs.
    $broad = @($docs, (& $clean $project.paths.plansDir), (& $clean $project.paths.planTasksDir) | Where-Object { $_ })

    $denied = @()
    $settingsPath = Join-Path $Root '.claude/settings.json'
    if (Test-Path -LiteralPath $settingsPath) {
        $settings = Get-Content -Raw -Encoding UTF8 -LiteralPath $settingsPath | ConvertFrom-Json
        foreach ($rule in @($settings.permissions.deny)) {
            if ([string]$rule -notmatch '^Read\(\./(.+?)(?:/\*\*)?\)$') { continue }
            $dir = $Matches[1].TrimEnd('/')
            if ($dir.Equals($docs, [StringComparison]::OrdinalIgnoreCase) -or $dir.StartsWith("$docs/", [StringComparison]::OrdinalIgnoreCase)) { $denied += $dir }
        }
    }
    return @{ Root = $rootPath; Docs = $docs; Broad = $broad; Denied = @($denied | Select-Object -Unique) }
}

# Path relative to the workspace root, with forward slashes; '' for the root itself, $null outside it or when unreadable.
function Get-RootRelativePath {
    param([string]$Path, [string]$BaseDir, [string]$Root)
    try {
        $p = $Path -replace '\\', '/'
        if ($p -match '^/([A-Za-z])(/.*)?$') { $p = "$($Matches[1]):$(if ($Matches[2]) { $Matches[2] } else { '/' })" }
        if (-not [IO.Path]::IsPathRooted($p)) { $p = "$(($BaseDir -replace '\\', '/').TrimEnd('/'))/$p" }
        $full = ([IO.Path]::GetFullPath($p) -replace '\\', '/').TrimEnd('/')
    }
    catch { return $null }
    if ($full.Equals($Root, [StringComparison]::OrdinalIgnoreCase)) { return '' }
    if ($full.StartsWith("$Root/", [StringComparison]::OrdinalIgnoreCase)) { return $full.Substring($Root.Length + 1) }
    return $null
}

# The closed folder that holds the path (a path relative to the root), otherwise $null.
function Get-ClosedFolderOfPath {
    param([string]$Relative, $Config)
    if ($null -eq $Relative) { return $null }
    foreach ($dir in $Config.Denied) {
        if ($Relative.Equals($dir, [StringComparison]::OrdinalIgnoreCase) -or $Relative.StartsWith("$dir/", [StringComparison]::OrdinalIgnoreCase)) { return $dir }
    }
    return $null
}

# The closed folder a text (a glob or a command) names, otherwise $null.
function Get-ClosedFolderInText {
    param([string]$Text, $Config)
    $normalized = $Text -replace '\\', '/'
    foreach ($dir in $Config.Denied) {
        if ($normalized -match ('(?i)(?<![\w.-])' + [regex]::Escape($dir) + '(?![\w.-])')) { return $dir }
    }
    return $null
}

# $null when the call may run, otherwise the block reason.
function Test-DocReadCall {
    param([string]$Tool, $ToolInput, [string]$Cwd, $Config)
    $root = $Config.Root
    $base = if ($Cwd) { $Cwd } else { $root }
    $closedHelp = 'is closed for reading (a Read deny rule in .claude/settings.json). Do not read, search or list it unless the user asks; to read one on request, the user lifts the deny rule.'

    if ($Tool -eq 'Read') {
        $file = [string]$ToolInput.file_path
        if (-not $file -or $ToolInput.limit -or $ToolInput.offset -or -not (Test-Path -LiteralPath $file -PathType Leaf)) { return $null }
        $relative = Get-RootRelativePath $file $base $root
        if ($null -eq $relative -or -not $relative.StartsWith("$($Config.Docs)/", [StringComparison]::OrdinalIgnoreCase)) { return $null }
        $size = (Get-Item -LiteralPath $file).Length
        if ($size -gt $script:MaxBytes) {
            return "'$file' is $([int]($size / 1KB)) KB. Read it in parts with offset/limit, or Grep it for the section you need."
        }
        return $null
    }

    if ($Tool -eq 'Grep' -or $Tool -eq 'Glob') {
        $path = [string]$ToolInput.path
        $closed = Get-ClosedFolderOfPath (Get-RootRelativePath $(if ($path) { $path } else { $base }) $base $root) $Config
        if (-not $closed) { $closed = Get-ClosedFolderInText ([string]$ToolInput.glob) $Config }
        if (-not $closed -and $Tool -eq 'Glob') { $closed = Get-ClosedFolderInText ([string]$ToolInput.pattern) $Config }
        if ($closed) { return "'$closed' $closedHelp" }
        if ($Tool -eq 'Grep' -and $path -and -not $ToolInput.glob -and -not $ToolInput.type) {
            $normalized = ($path -replace '\\', '/').TrimEnd('/')
            $broad = ($Config.Broad | ForEach-Object { [regex]::Escape($_) }) -join '|'
            if ($normalized -match "(^|/)($broad)`$") {
                return "Grep over '$path' without a glob/type filter would scan too much. Add glob (e.g. '*.md') and a narrower subfolder."
            }
        }
        return $null
    }

    if ($script:ShellTools -contains $Tool) {
        $command = [string]$ToolInput.command
        $docsWild = [regex]::Escape($Config.Docs).Replace('/', '[\\/]')
        if ($command -match "(?i)\b(cat|type|gc|Get-Content|head|tail)\b[^|;&]*$docsWild[\\/][^\s|;&]*\*") {
            return 'Reading the docs with a wildcard dumps many files into context.'
        }
        $closed = Get-ClosedFolderInText $command $Config
        if ($closed -and $command -match "(?i)$script:ReaderWords") { return "'$closed' $closedHelp" }
    }
    return $null
}

# Processes one hook payload. Returns @{ ExitCode; StdOut; StdErr }.
function Invoke-DocReadGuard {
    param([string]$RawJson, [string]$Root = (Join-Path $PSScriptRoot '..\..'))
    $result = @{ ExitCode = 0; StdOut = ''; StdErr = '' }
    try {
        $payload = $RawJson.TrimStart([char]0xFEFF) | ConvertFrom-Json
        $config = Get-DocGuardConfig -Root $Root
        $reason = Test-DocReadCall ([string]$payload.tool_name) $payload.tool_input ([string]$payload.cwd) $config
        if ($reason) {
            $result.ExitCode = 2
            $result.StdErr = "[doc-read-guard] BLOCKED - $reason Start from $($config.Docs)/README.md (index), then open only the specific file you need."
        }
    }
    catch {
        $result.ExitCode = 1
        $result.StdErr = "[doc-read-guard] hook failed, call not blocked: $($_.Exception.Message)"
    }
    return $result
}

if ($MyInvocation.InvocationName -ne '.') {
    $r = Invoke-DocReadGuard -RawJson ([Console]::In.ReadToEnd())
    if ($r.StdErr) { [Console]::Error.WriteLine($r.StdErr) }
    exit $r.ExitCode
}
