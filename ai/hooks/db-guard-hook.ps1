# PreToolUse hook of the read-only database standard (ai/rules/database-access.md).
# - shell tools: BLOCKS direct database clients/drivers, EF database update/drop and any access to the connect folder
# - shell tools: BLOCKS running any file of the scripts folder (only .sql, through the runner, which validates it) and
#   running any other script whose content reaches the database by itself
# - Read/Grep: BLOCKS every file in the connect folder, and other files that hold a database password
# - Edit/Write: BLOCKS the connect folder; ASKS the user before a guard file (hooks, git gateway, policies) is changed
# Exit 2 blocks the call. An internal failure also blocks shell and read tools (fail closed); file edits stay possible
# so a broken guard can be repaired. Dot-source to get the functions (tests); run directly as a hook to process stdin.

. (Join-Path $PSScriptRoot 'hook-json.ps1')

$script:ShellTools = @('Bash', 'PowerShell', 'Monitor', 'mcp__terminal__run_in_terminal')
$script:ReadTools = @('Read', 'Grep')
$script:WriteTools = @('Edit', 'Write', 'NotebookEdit')
$script:Help = 'Database access is read-only: save the query under the scripts folder and run ai/tools/db/Invoke-DbQuery.ps1 -Env <env> -File <file.sql> (see ai/rules/database-access.md).'
$script:ScriptExtensions = 'ps1|psm1|bat|cmd|sh|bash|py|pyw|js|mjs|cjs|ts|csx|fsx|vbs|wsf|sql'
# Command words that only read, write or manage a file. Any other command that names a script file counts as running it.
$script:PassiveWords = '^(?:git|cat|type|gc|Get-Content|Get-Item|Get-ChildItem|gci|ls|dir|rg|grep|egrep|fgrep|findstr|sls|Select-String|head|tail|wc|diff|stat|Test-Path|Resolve-Path|Get-FileHash|code|cd|pushd|Set-Location|echo|printf|Write-Output|Write-Host|Set-Content|Add-Content|Clear-Content|Out-File|tee|rm|del|Remove-Item|cp|Copy-Item|mv|Move-Item|Rename-Item|mkdir|New-Item)$'

function Get-DbGuardConfig {
    param([string]$Root = (Join-Path $PSScriptRoot '..\..'))
    $rootPath = [IO.Path]::GetFullPath($Root)
    $project = Read-HookJson (Join-Path $rootPath 'ai\project.json')
    $policy = Get-Content -Raw -LiteralPath (Join-Path $rootPath 'ai\rules\db-guard-policy.json') | ConvertFrom-Json
    $connect = ([string]$project.paths.dbConnectDir -replace '\\', '/').Trim('/')
    if (-not $connect) { throw 'ai/project.json has no paths.dbConnectDir.' }
    $scripts = ([string]$project.paths.sqlScriptsDir -replace '\\', '/').Trim('/')
    if (-not $scripts) { throw 'ai/project.json has no paths.sqlScriptsDir.' }
    return @{ Root = ($rootPath -replace '\\', '/').TrimEnd('/'); Connect = $connect; Scripts = $scripts; Policy = $policy }
}

# Absolute path with forward slashes; Git Bash "/c/..." paths are mapped to "C:/...".
function ConvertTo-FullPath {
    param([string]$Path, [string]$BaseDir)
    $p = $Path -replace '\\', '/'
    if ($p -match '^/([A-Za-z])(/.*)?$') { $p = "$($Matches[1]):$(if ($Matches[2]) { $Matches[2] } else { '/' })" }
    if (-not [IO.Path]::IsPathRooted($p)) { $p = "$(($BaseDir -replace '\\', '/').TrimEnd('/'))/$p" }
    return ([IO.Path]::GetFullPath($p) -replace '\\', '/').TrimEnd('/')
}

function Test-PathWithin {
    param([string]$Path, [string]$Dir)
    return $Path.Equals($Dir, [StringComparison]::OrdinalIgnoreCase) -or $Path.StartsWith("$Dir/", [StringComparison]::OrdinalIgnoreCase)
}

# True when a command reads many files at once (recursive search or wildcard) from a folder above the connect folder.
function Test-SweepingRead {
    param([string]$Text, [string]$Cwd, $Config)
    $segments = $Config.Connect -split '/'
    if ($segments.Count -lt 2) { return $false }

    # Wildcard in the first levels of the SQL tree: "<top>/*/...", "<top>/<parent>/*/...".
    $above = @($segments | Select-Object -SkipLast 1)
    for ($depth = 1; $depth -le $above.Count; $depth++) {
        $prefix = [regex]::Escape(($above[0..($depth - 1)] -join '/'))
        if ($Text -match "(?i)(?<![\w.-])$prefix/[^/\s'`"|;&]*\*") { return $true }
    }

    $recursive = $Text -match '(?i:\b[ef]?grep\b[^|;&]*\s(?:--recursive\b|--dereference-recursive\b))' -or
        $Text -cmatch '\b[ef]?grep\b[^|;&]*\s-[A-Za-z]*[rR]' -or
        $Text -match '(?i)\bfindstr\b[^|;&]*\s/s\b' -or
        $Text -cmatch '\brg\b[^|;&]*\s(?:--no-ignore\S*|-u+)(?=\s|$)' -or
        ($Text -match '(?i)\s-Recurse\b' -and $Text -match '(?i)\b(?:Select-String|sls|Get-Content|gc|cat|type)\b')
    if (-not $recursive) { return $false }

    $base = if ($Cwd) { ConvertTo-FullPath $Cwd $Config.Root } else { $Config.Root }
    $connectFull = "$($Config.Root)/$($Config.Connect)"
    # A folder from the workspace root down to the connect folder contains the connect files.
    $covers = { param($dir) (Test-PathWithin $dir $Config.Root) -and (Test-PathWithin $connectFull $dir) }
    $folders = @(foreach ($token in ($Text -split '[\s''"|;&=(){},]+')) {
            if (-not $token -or $token.StartsWith('-') -or $token -match '[<>*?]') { continue }
            try { $full = ConvertTo-FullPath $token $base } catch { continue }
            if (Test-Path -LiteralPath $full -PathType Container) { $full }
        })
    if ($folders.Count -eq 0) { return [bool](& $covers $base) }
    return @($folders | Where-Object { & $covers $_ }).Count -gt 0
}

# Head filter for script files, applied when a command is about to run one.
function Test-ScriptRun {
    param([string]$Command, [string]$Cwd, $Config)
    $joined = $Command -replace '(?:`|(?<=\s)\\)\r?\n', ' '
    $text = $joined -replace '\\', '/' -replace '/{2,}', '/'
    $base = if ($Cwd) { ConvertTo-FullPath $Cwd $Config.Root } else { $Config.Root }
    # A relative script name may refer to the current folder, the workspace root or a folder the command moves into.
    $moves = '(?i)(?<![\w.-])(?:cd|pushd|sl|Set-Location|Push-Location)\s+(?:-(?:Literal)?Path\s+)?["'']?([^\s"'';|&]+)'
    $folders = @($base, $Config.Root) + @(foreach ($m in [regex]::Matches($text, $moves)) {
            try { ConvertTo-FullPath $m.Groups[1].Value $base } catch { continue }
        })
    $piped = $text -match '(?i)\|\s*(?:bash|sh|zsh|cmd|pwsh|powershell|python3?|py|node)(?:\.exe)?(?![\w.-])|(?<![\w.-])(?:iex|Invoke-Expression)(?![\w.-])'
    $ext = $script:ScriptExtensions
    $patterns = @("[`"']([^`"'\r\n]+\.(?:$ext))[`"']", "([^\s`"'<>(){},=]+\.(?:$ext))(?![\w.-])")
    $scriptsFull = "$($Config.Root)/$($Config.Scripts)"
    $scriptsNamed = '(?i)(?<![\w.-])' + [regex]::Escape($Config.Scripts) + '/'
    $block = { param($why) @{ Decision = 'block'; Reason = $why } }

    foreach ($segment in ($text -split '&&|\|\||[;|\r\n]')) {
        $word = if ($segment -match '^\s*(?:\$[\w:]+\s*=\s*)?[({\s]*([^\s(){}]+)') { $Matches[1] } else { '' }
        if (-not $piped -and $word -match "(?i)$script:PassiveWords") { continue }
        $viaRunner = $segment -match '(?i)(?<![\w.-])Invoke-DbQuery\.ps1(?![\w.-])'
        $names = @(foreach ($p in $patterns) { foreach ($m in [regex]::Matches($segment, "(?i)$p")) { $m.Groups[1].Value } }) | Select-Object -Unique
        foreach ($name in $names) {
            $files = @(foreach ($folder in $folders) {
                    try { $full = ConvertTo-FullPath $name $folder } catch { continue }
                    if (Test-Path -LiteralPath $full -PathType Leaf) { $full }
                }) | Select-Object -Unique
            $isSql = $name -match '(?i)\.sql$'
            if ($name -match $scriptsNamed -or @($files | Where-Object { Test-PathWithin $_ $scriptsFull }).Count -gt 0) {
                if ($isSql -and $viaRunner) { continue }
                return (& $block "scripts-folder: '$name' is never run directly. Only .sql files run, through the runner, which validates them first.")
            }
            if ($isSql) { continue }
            foreach ($file in $files) {
                $relative = if (Test-PathWithin $file $Config.Root) { $file.Substring($Config.Root.Length).TrimStart('/') } else { $file }
                if (@($Config.Policy.trustedScripts | Where-Object { $relative -match "(?i)$_" }).Count -gt 0) { continue }
                if ((Get-Item -LiteralPath $file).Length -gt 5MB) { return (& $block "script-content: '$name' is too large to check.") }
                $content = [IO.File]::ReadAllText($file) -replace '\\', '/' -replace '/{2,}', '/'
                foreach ($rule in $Config.Policy.blockedCommands) {
                    if ($content -match "(?i)$($rule.regex)") {
                        return (& $block "script-content: '$name' reaches the database without the filter ($($rule.id)). Put the query in a .sql file.")
                    }
                }
                if ($content -match ('(?i)' + [regex]::Escape($Config.Connect) + '(?![\w.-])')) {
                    return (& $block "script-content: '$name' uses the connect folder.")
                }
            }
        }
    }
    return $null
}

function Test-ShellCall {
    param([string]$Command, [string]$Cwd, $Config)
    if ([string]::IsNullOrWhiteSpace($Command)) { return $null }
    $text = $Command -replace '\\', '/' -replace '/{2,}', '/'
    foreach ($rule in $Config.Policy.blockedCommands) {
        if ($text -match "(?i)$($rule.regex)") { return @{ Decision = 'block'; Reason = "$($rule.id): $($rule.reason)" } }
    }

    # The connect folder, written as a full relative path, as "<parent>/<leaf>", or relative to a current folder near it.
    $segments = $Config.Connect -split '/'
    $tail = ($segments | Select-Object -Last 2) -join '/'
    $leaf = $segments[-1]
    $connectFull = "$($Config.Root)/$($Config.Connect)"
    $mentions = $text -match ('(?i)' + [regex]::Escape($tail) + '(?![\w.-])')
    # "cd <parent> && cat <leaf>/x": both folder names appear, even though the full path never does.
    if ($segments.Count -gt 2) {
        $word = { param($s) '(?i)(?<![\w.-])' + [regex]::Escape($s) + '(?![\w.-])' }
        if ($text -match (& $word $segments[-2]) -and $text -match (& $word $leaf)) { $mentions = $true }
    }
    if ($Cwd) {
        $here = ConvertTo-FullPath $Cwd $Config.Root
        if (Test-PathWithin $here $connectFull) { $mentions = $true }
        $inside = (Test-PathWithin $here "$($Config.Root)/$($segments[0])") -and $segments.Count -gt 1
        if ($inside -and $text -match ('(?i)(?<![\w.-])' + [regex]::Escape($leaf) + '(?![\w.-])')) { $mentions = $true }
    }
    if ($mentions) { return @{ Decision = 'block'; Reason = 'connect-folder: nobody reads the files in this folder; only the runner connects with them.' } }
    if (Test-SweepingRead $text $Cwd $Config) {
        return @{ Decision = 'block'; Reason = 'connect-folder: this recursive or wildcard read would reach the connect files. Name a folder that does not contain them, or use the search tool.' }
    }
    $run = Test-ScriptRun $Command $Cwd $Config
    if ($run) { return $run }

    $guard = '(?:ai/tools/db(?![\w-])|ai/tools/git/lib|ai/hooks/|db-guard|git-guard-policy|shell-policy|pre-tool-hook\.ps1|database-access\.md|\.claude/settings)'
    $writes = '\b(?:Set-Content|Add-Content|Clear-Content|Out-File|Remove-Item|Move-Item|Copy-Item|Rename-Item|New-Item|rm|mv|cp|tee|del)\b|\bsed\s+-i|WriteAll(?:Text|Lines|Bytes)'
    foreach ($segment in ($text -split '&&|\|\||[;\r\n]')) {
        if (($segment -match "(?i)$guard" -and $segment -match "(?i)$writes") -or $segment -match "(?i)(?<![0-9&=-])>{1,2}\s*['""]?[^\s'""|;&]*$guard") {
            return @{ Decision = 'ask'; Reason = 'This command looks like it changes the database guard.' }
        }
    }
    return $null
}

# True when the file holds a database password (a :connect line with -P, or a connection string).
function Test-SecretFile {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $false }
    if ((Get-Item -LiteralPath $Path).Length -gt 5MB) { return $false }
    $content = [IO.File]::ReadAllText($Path)
    return $content -match '(?im)^\s*:connect\b[^\r\n]*\s-P\s|\b(?:password|pwd)\s*=\s*[^;''"\s<>{}$*]{6,}'
}

function Test-FileCall {
    param([string]$Tool, $ToolInput, [string]$Cwd, $Config)
    $base = if ($Cwd) { $Cwd } else { $Config.Root }
    $raw = @($ToolInput.file_path, $ToolInput.notebook_path, $ToolInput.path | Where-Object { $_ }) | Select-Object -First 1
    if (-not $raw) { if ($Tool -ne 'Grep') { return $null }; $raw = $base }
    $path = ConvertTo-FullPath $raw $base
    $connectFull = "$($Config.Root)/$($Config.Connect)"
    $sqlRoot = "$($Config.Root)/$(($Config.Connect -split '/')[0])"
    $inConnect = Test-PathWithin $path $connectFull
    $block = { param($why) @{ Decision = 'block'; Reason = $why } }

    if ($Tool -eq 'Grep') {
        if ($inConnect) { return (& $block 'connect-folder: searching the connect files would print passwords.') }
        # A search that starts above the connect folder, but below the workspace root, reaches it.
        if ((Test-PathWithin $path $sqlRoot) -and (Test-PathWithin $connectFull $path)) {
            return (& $block "connect-folder: this search covers $($Config.Connect). Search a folder that does not contain it.")
        }
        # A glob can pull git-ignored folders into a search that starts higher up.
        $named = @(($Config.Connect -split '/') | Select-Object -SkipLast 1 | ForEach-Object { [regex]::Escape($_) }) -join '|'
        if ($named -and ([string]$ToolInput.glob) -match "(?i)(?<![\w.-])(?:$named)/") {
            return (& $block 'connect-folder: this search glob can reach the connect files.')
        }
        if (Test-SecretFile $path) { return (& $block 'secret-file: this file holds a database password.') }
        return $null
    }
    if ($Tool -eq 'Read') {
        if ($inConnect) { return (& $block 'connect-folder: nobody reads the files in this folder; only the runner connects with them.') }
        if ((Test-PathWithin $path $sqlRoot) -and (Test-SecretFile $path)) { return (& $block 'secret-file: this file holds a database password.') }
        return $null
    }
    if ($inConnect) { return (& $block 'connect-folder: connect files are managed by the user only.') }
    if (Test-PathWithin $path $Config.Root) {
        $relative = $path.Substring($Config.Root.Length).TrimStart('/')
        # A worktree copy of the workspace is not the live guard, so only paths from the real root are protected.
        foreach ($pattern in $Config.Policy.protectedFiles) {
            if ($relative -match "(?i)$pattern") { return @{ Decision = 'ask'; Reason = "$relative is part of the guard setup (hooks, gateway or policy)." } }
        }
    }
    return $null
}

# Processes one hook payload. Returns @{ ExitCode; StdOut; StdErr }.
function Invoke-DbGuard {
    param([string]$RawJson, [string]$Root = (Join-Path $PSScriptRoot '..\..'))
    $result = @{ ExitCode = 0; StdOut = ''; StdErr = '' }
    $tool = ''
    try {
        $payload = $RawJson | ConvertFrom-Json
        $tool = [string]$payload.tool_name
        $config = Get-DbGuardConfig -Root $Root
        $verdict = $null
        if ($script:ShellTools -contains $tool) { $verdict = Test-ShellCall ([string]$payload.tool_input.command) ([string]$payload.cwd) $config }
        elseif ($script:ReadTools -contains $tool -or $script:WriteTools -contains $tool) {
            $verdict = Test-FileCall $tool $payload.tool_input ([string]$payload.cwd) $config
        }
        if (-not $verdict) { return $result }
        if ($verdict.Decision -eq 'block') {
            $result.ExitCode = 2
            $result.StdErr = "[db-guard] BLOCKED - $($verdict.Reason) $script:Help"
        }
        else {
            $result.StdOut = @{ hookSpecificOutput = @{ hookEventName = 'PreToolUse'; permissionDecision = 'ask'; permissionDecisionReason = "[db-guard] $($verdict.Reason)" } } |
                ConvertTo-Json -Compress -Depth 4
        }
    }
    catch {
        $closed = $script:WriteTools -notcontains $tool
        $result.ExitCode = if ($closed) { 2 } else { 1 }
        $result.StdErr = "[db-guard] hook failed$(if ($closed) { ', call blocked' }): $($_.Exception.Message)"
    }
    return $result
}

if ($MyInvocation.InvocationName -ne '.') {
    $r = Invoke-DbGuard -RawJson ([Console]::In.ReadToEnd())
    if ($r.StdOut) { [Console]::Out.WriteLine($r.StdOut) }
    if ($r.StdErr) { [Console]::Error.WriteLine($r.StdErr) }
    exit $r.ExitCode
}
