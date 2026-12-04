# PreToolUse hook of the search scope rule (ai/rules/workspace-conventions.md): search only inside the open workspace.
# - Glob/Grep: BLOCKS a search whose folder is outside the workspace
# - shell tools: BLOCKS a search or listing command that names, or runs in, a folder outside the workspace
# Opening one exact file outside the workspace stays possible, as do the memory, tool-result and scratchpad folders of
# the current session. The shell check is a heuristic: it knows the usual search commands, not every way to walk a disk.
# Exit 2 blocks the call, also when the hook fails. Dot-source to get the functions (tests); run directly as a hook.
# Keep compatible with Windows PowerShell 5.1.

$script:ShellTools = @('Bash', 'PowerShell', 'Monitor', 'mcp__terminal__run_in_terminal')
$script:SearchWords = '^(?:rg|grep|egrep|fgrep|findstr|find|fd|ag|ack|tree|es|ls|dir|gci|Get-ChildItem|sls|Select-String|ls-files|where\.exe)(?:\.exe)?$'
$script:CdWords = '^(?:cd|chdir|pushd|sl|Set-Location|Push-Location)$'
$script:Help = 'Search only inside the workspace. If the information is not there, tell the user and ask for the exact file path.'

# Absolute path with forward slashes; Git Bash "/c/..." paths are mapped to "C:/...".
function ConvertTo-SearchPath {
    param([string]$Path, [string]$BaseDir)
    $p = $Path -replace '\\', '/'
    if ($p -match '^/([A-Za-z])(/.*)?$') { $p = "$($Matches[1]):$(if ($Matches[2]) { $Matches[2] } else { '/' })" }
    if ($p -match '^[A-Za-z]:$') { $p = "$p/" }
    if (-not [IO.Path]::IsPathRooted($p)) { $p = "$(($BaseDir -replace '\\', '/').TrimEnd('/'))/$p" }
    return ([IO.Path]::GetFullPath($p) -replace '\\', '/').TrimEnd('/')
}

function Expand-SearchToken {
    param([string]$Token)
    $lookup = { param($m) $v = [Environment]::GetEnvironmentVariable($m.Groups[1].Value); if ($v) { $v } else { $m.Value } }
    $t = [regex]::Replace($Token, '^~(?=$|[\\/])', { $HOME })
    $t = [regex]::Replace($t, '(?i)\$\{?env:(\w+)\}?', $lookup)
    $t = [regex]::Replace($t, '(?i)\$\{?HOME\}?(?!\w)', { $HOME })
    $t = [regex]::Replace($t, '%(\w+)%', $lookup)
    return [regex]::Replace($t, '\$\{?([A-Z][A-Z0-9_]+)\}?', $lookup)
}

function Get-SearchScope {
    param($Payload, [string]$Root)
    $rootPath = ([IO.Path]::GetFullPath($Root) -replace '\\', '/').TrimEnd('/')
    # A copy of the workspace under .claude/worktrees belongs to the workspace that holds it.
    $rootPath = $rootPath -replace '/\.claude/worktrees/[^/]+$', ''
    $folders = @($rootPath)
    $session = [string]$Payload.session_id
    $transcript = [string]$Payload.transcript_path
    if ($session -and $transcript) {
        $project = (Split-Path -Parent $transcript) -replace '\\', '/'
        $folders += "$project/memory", "$project/$session"
    }
    $temp = ([IO.Path]::GetTempPath() -replace '\\', '/').TrimEnd('/')
    return @{ Root = $rootPath; Folders = $folders; Session = $session; SessionTemp = "$temp/claude" }
}

function Test-FolderWithin {
    param([string]$Path, [string]$Dir)
    return $Path.Equals($Dir, [StringComparison]::OrdinalIgnoreCase) -or $Path.StartsWith("$Dir/", [StringComparison]::OrdinalIgnoreCase)
}

function Test-InScope {
    param([string]$Path, $Scope)
    foreach ($folder in $Scope.Folders) { if (Test-FolderWithin $Path $folder) { return $true } }
    if (-not $Scope.Session -or -not (Test-FolderWithin $Path $Scope.SessionTemp)) { return $false }
    return $Path -match ('/' + [regex]::Escape($Scope.Session) + '(?:/|$)')
}

# The path when it is an existing folder outside the scope, otherwise nothing: an exact file may be opened.
function Get-OutsideFolder {
    param([string]$Path, [string]$BaseDir, $Scope)
    $p = $Path -replace '\\', '/'
    $wild = $p.IndexOfAny([char[]]'*?[{')
    if ($wild -ge 0) {
        # A wildcard path searches the folder before the first wildcard.
        $slash = $p.Substring(0, $wild).LastIndexOf('/')
        if ($slash -lt 0) { return $null }
        $p = $p.Substring(0, $slash + 1)
    }
    try { $full = ConvertTo-SearchPath $p $BaseDir } catch { return $null }
    if (Test-InScope $full $Scope) { return $null }
    if (Test-Path -LiteralPath "$full/" -PathType Container -ErrorAction SilentlyContinue) { return "$full/" }
    return $null
}

function Test-SearchToolCall {
    param([string]$Tool, $ToolInput, [string]$Cwd, $Scope)
    $base = if ($ToolInput.path) { ConvertTo-SearchPath ([string]$ToolInput.path) $Cwd } else { ConvertTo-SearchPath $Cwd $Scope.Root }
    if ($Tool -eq 'Glob') {
        $pattern = [string]$ToolInput.pattern
        $rooted = $pattern -match '^(?:[A-Za-z]:|[\\/]|~)'
        if ($rooted -or $pattern -match '(?:^|[\\/])\.\.(?:[\\/]|$)') {
            $outside = Get-OutsideFolder (Expand-SearchToken $pattern) $base $Scope
            if ($outside -or $rooted) { return $outside }
        }
    }
    return Get-OutsideFolder $base $Scope.Root $Scope
}

# Commands of a shell text, each a list of @{ Text; Quoted }.
function Split-ShellCommand {
    param([string]$Command)
    $current = New-Object Collections.ArrayList
    # Parentheses only group commands; a path that holds one has to be quoted.
    foreach ($m in [regex]::Matches($Command, '"[^"]*"|''[^'']*''|[|;&\r\n]+|[^\s|;&''"()]+')) {
        $value = $m.Value
        if ($value -match '^[|;&\r\n]') {
            if ($current.Count -gt 0) { , $current.ToArray(); $current.Clear() }
            continue
        }
        if ($value -match '^["'']') { $null = $current.Add(@{ Text = $value.Substring(1, $value.Length - 2); Quoted = $true }); continue }
        $value = $value -replace '^\{+', '' -replace '\}+$', '' -replace '^--?[\w-]+[=:]', ''
        foreach ($part in ($value -split ',')) { if ($part) { $null = $current.Add(@{ Text = $part; Quoted = $false }) } }
    }
    if ($current.Count -gt 0) { , $current.ToArray() }
}

# The expanded path of an argument, or nothing when the argument is a flag, a pattern or a plain name.
function Get-PathArgument {
    param($Token, [string]$Tool, [bool]$CmdFlags)
    $text = $Token.Text
    if ($text -match '://|[<>]|^-|^/dev/') { return $null }
    if (-not $Token.Quoted) {
        if ($CmdFlags -and $text -match '^/[A-Za-z?](?::.*)?$') { return $null }
        if ($Tool -eq 'Bash' -and $text -match '^\\(?!\\)') { return $null }
    }
    $path = Expand-SearchToken $text
    # Quoted arguments are often regular expressions, so only clear path shapes count.
    $shape = if ($Token.Quoted) { '^(?:[A-Za-z]:(?:[\\/]|$)|/[\w.-]+/|~|\\\\[\w.-]+\\)|(?:^|[\\/])\.\.(?:[\\/]|$)' }
    else { '[\\/]|^\.\.$|^~$|^[A-Za-z]:$' }
    if ($path -match $shape) { return $path }
    return $null
}

function Test-SearchCommand {
    param([string]$Command, [string]$Tool, [string]$Cwd, $Scope)
    $folder = ConvertTo-SearchPath $Cwd $Scope.Root
    foreach ($tokens in @(Split-ShellCommand $Command)) {
        if (-not $tokens[0].Quoted -and $tokens[0].Text -match "(?i)$script:CdWords") {
            $target = @($tokens | Select-Object -Skip 1 | Where-Object { $_.Text -notmatch '^(?:-|/d$)' }) | Select-Object -First 1
            if ($target) { try { $folder = ConvertTo-SearchPath (Expand-SearchToken $target.Text) $folder } catch { } }
            continue
        }
        $words = @($tokens | Where-Object { -not $_.Quoted } | ForEach-Object { $_.Text })
        $search = @($words | Where-Object { $_ -match "(?i)$script:SearchWords" -or ($_ -eq 'where' -and $words -contains '/r') })
        if ($search.Count -eq 0) { continue }
        $cmdFlags = @($search | Where-Object { $_ -match '(?i)^(?:findstr|where)' -or ($Tool -ne 'Bash' -and $_ -match '(?i)^(?:dir|tree)') }).Count -gt 0
        $namesInside = $false
        $skipNext = $false
        foreach ($token in $tokens) {
            # The target of an output redirection is written, not searched.
            if ($skipNext) { $skipNext = $false; continue }
            if (-not $token.Quoted -and $token.Text -match '^\d?>>?$') { $skipNext = $true; continue }
            $path = Get-PathArgument $token $Tool $cmdFlags
            if (-not $path) { continue }
            $outside = Get-OutsideFolder $path $folder $Scope
            if ($outside) { return $outside }
            if ($path -match '^(?:[A-Za-z]:|/)') { $namesInside = $true }
        }
        # Without an absolute path the command searches the folder it runs in.
        if (-not $namesInside) {
            $outside = Get-OutsideFolder $folder $Scope.Root $Scope
            if ($outside) { return $outside }
        }
    }
    return $null
}

# Processes one hook payload. Returns @{ ExitCode; StdOut; StdErr }.
function Invoke-SearchGuard {
    param([string]$RawJson, [string]$Root = (Join-Path $PSScriptRoot '..\..'))
    $result = @{ ExitCode = 0; StdOut = ''; StdErr = '' }
    try {
        $payload = $RawJson.TrimStart([char]0xFEFF) | ConvertFrom-Json
        $tool = [string]$payload.tool_name
        $scope = Get-SearchScope $payload $Root
        $cwd = if ($payload.cwd) { [string]$payload.cwd } else { $scope.Root }
        $outside = $null
        if ($tool -eq 'Glob' -or $tool -eq 'Grep') { $outside = Test-SearchToolCall $tool $payload.tool_input $cwd $scope }
        elseif ($script:ShellTools -contains $tool) { $outside = Test-SearchCommand ([string]$payload.tool_input.command) $tool $cwd $scope }
        if ($outside) {
            $result.ExitCode = 2
            $result.StdErr = "[search-guard] BLOCKED - search outside the workspace: '$outside'. $script:Help"
        }
    }
    catch {
        $result.ExitCode = 2
        $result.StdErr = "[search-guard] hook failed, call blocked: $($_.Exception.Message)"
    }
    return $result
}

if ($MyInvocation.InvocationName -ne '.') {
    $r = Invoke-SearchGuard -RawJson ([Console]::In.ReadToEnd())
    if ($r.StdErr) { [Console]::Error.WriteLine($r.StdErr) }
    exit $r.ExitCode
}
