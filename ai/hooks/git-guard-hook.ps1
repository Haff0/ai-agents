# Pre-tool hook of the git gateway (ai/rules/git-gateway.md), shared by every AI CLI:
# - BLOCKS a shell command that starts git directly (also inside "bash -c", "pwsh -Command", "cmd /c", iex, aliases)
# - BLOCKS running a script file that starts git itself, unless the script is trusted by the policy
# - BLOCKS pull request writes through gh or the Bitbucket API, and tampering with the variables the guard relies on
# An internal failure blocks too (fail closed). Dot-source to get the functions (tests); run directly to process stdin.
#
# -Client selects the payload and answer format: claude, codex, copilot, cursor, gemini, agy.
# It reads text, so it is a guardrail: the git hooks in ai/hooks/git are the second layer.
# Keep it compatible with Windows PowerShell 5.1.
param([string]$Client = 'claude')

$script:ShellTools = @('Bash', 'bash', 'PowerShell', 'powershell', 'Monitor', 'mcp__terminal__run_in_terminal', 'run_shell_command', 'run_command', 'shell')
$script:ScriptExtensions = 'ps1|psm1|bat|cmd|sh|bash|py|pyw|js|mjs|cjs'
$script:ScriptPattern = "(?i)\.($script:ScriptExtensions)$"
# The only characters the tokenizer acts on, outside and inside double quotes. Other runs are copied in one step.
$script:SpecialChars = [char[]]@('@', "'", '"', '<', '#', '\', '`', ' ', "`t", "`r", ',', "`n", ';', '|', '&', '(', ')', '{', '}')
$script:QuotedSpecialChars = [char[]]@('"', '\', '`', '$')
# Words that only start the command that follows them.
$script:PrefixWords = @('then', 'do', 'else', 'elif', 'if', 'while', 'until', '!', 'time', 'exec', 'command', 'builtin', 'env', 'sudo', 'nohup', 'nice', 'stdbuf', 'timeout', 'xargs', 'call', 'return', 'winpty', 'start')

function Get-GitGuardConfig {
    param([string]$Root = (Join-Path $PSScriptRoot '..\..'))
    $rootPath = [IO.Path]::GetFullPath($Root)
    $policy = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $rootPath 'ai\rules\git-guard-policy.json') | ConvertFrom-Json
    if (-not $policy.protectedEnvironmentVariables) { throw 'ai/rules/git-guard-policy.json has no protectedEnvironmentVariables.' }
    # Built once here: a checked script file asks for it once per command.
    $variables = (@($policy.protectedEnvironmentVariables) | ForEach-Object { [regex]::Escape($_) }) -join '|'
    return @{ Root = ($rootPath -replace '\\', '/').TrimEnd('/'); Policy = $policy; Variables = $variables }
}

# Index of the ")" that closes the "(" before $Start, skipping quoted text.
function Find-ClosingParenthesis {
    param([string]$Text, [int]$Start)
    $depth = 1
    $quote = [char]0
    for ($i = $Start; $i -lt $Text.Length; $i++) {
        $c = $Text[$i]
        if ($quote -ne [char]0) { if ($c -eq $quote) { $quote = [char]0 }; continue }
        if ($c -eq [char]39 -or $c -eq [char]34) { $quote = $c }
        elseif ($c -eq '(') { $depth++ }
        elseif ($c -eq ')') { $depth--; if ($depth -eq 0) { return $i } }
    }
    return $Text.Length
}

# Splits command text into commands. Each command is @{ Words; Quoted; Called; Heredoc }.
# $Shell is 'bash', 'powershell' or 'unknown'. Command substitutions inside strings are returned as commands too.
function Split-ShellCommand {
    param([string]$Text, [string]$Shell = 'unknown')
    $commands = New-Object System.Collections.Generic.List[object]
    $words = New-Object System.Collections.Generic.List[string]
    $quoted = New-Object System.Collections.Generic.List[bool]
    $word = New-Object System.Text.StringBuilder
    $inWord = $false
    $wordQuoted = $false
    $called = $false
    $heredocs = New-Object System.Collections.Generic.List[object]
    $nested = New-Object System.Collections.Generic.List[string]
    $n = $Text.Length
    $i = 0
    $special = $script:SpecialChars
    $quotedSpecial = $script:QuotedSpecialChars

    # Both blocks are dot-sourced, so they work on the variables of this function.
    $endWord = {
        if ($inWord) {
            $words.Add($word.ToString()); $quoted.Add($wordQuoted)
            [void]$word.Clear()
            $inWord = $false
            $wordQuoted = $false
        }
    }
    $endCommand = {
        if ($words.Count -gt 0) {
            $commands.Add(@{ Words = $words.ToArray(); Quoted = $quoted.ToArray(); Called = $called; Heredoc = $null })
            $words.Clear(); $quoted.Clear()
        }
        $called = $false
    }

    while ($i -lt $n) {
        $stop = $Text.IndexOfAny($special, $i)
        if ($stop -ne $i) {
            if ($stop -lt 0) { $stop = $n }
            [void]$word.Append($Text, $i, $stop - $i); $inWord = $true
            $i = $stop
            continue
        }
        $c = $Text[$i]
        $next = if ($i + 1 -lt $n) { $Text[$i + 1] } else { [char]0 }

        # PowerShell here-string.
        if ($c -eq '@' -and ($next -eq [char]39 -or $next -eq [char]34) -and $Shell -ne 'bash') {
            $open = [regex]::Match($Text.Substring($i), "^@$next[ \t]*\r?\n")
            if ($open.Success) {
                $from = $i + $open.Length
                $close = [regex]::Match($Text.Substring($from), "(?m)^$next@")
                $length = if ($close.Success) { $close.Index } else { $n - $from }
                $body = $Text.Substring($from, $length)
                if ($next -eq [char]34) { foreach ($m in [regex]::Matches($body, '\$\(')) { $s = $m.Index + 2; $nested.Add($body.Substring($s, (Find-ClosingParenthesis $body $s) - $s)) } }
                [void]$word.Append($body); $inWord = $true; $wordQuoted = $true
                $i = $from + $length + $(if ($close.Success) { 2 } else { 0 })
                continue
            }
        }
        if ($c -eq [char]39) {
            $end = $Text.IndexOf([char]39, $i + 1)
            if ($end -lt 0) { $end = $n }
            [void]$word.Append($Text.Substring($i + 1, $end - $i - 1)); $inWord = $true; $wordQuoted = $true
            $i = $end + 1
            continue
        }
        if ($c -eq [char]34) {
            $j = $i + 1
            while ($j -lt $n -and $Text[$j] -ne [char]34) {
                $stop = $Text.IndexOfAny($quotedSpecial, $j)
                if ($stop -ne $j) {
                    if ($stop -lt 0) { $stop = $n }
                    [void]$word.Append($Text, $j, $stop - $j)
                    $j = $stop
                    continue
                }
                $d = $Text[$j]
                if (($d -eq '\' -and $Shell -ne 'powershell') -and $j + 1 -lt $n -and ('"\$`'.IndexOf($Text[$j + 1]) -ge 0)) { [void]$word.Append($Text[$j + 1]); $j += 2; continue }
                if ($d -eq '`' -and $Shell -eq 'powershell' -and $j + 1 -lt $n) { [void]$word.Append($Text[$j + 1]); $j += 2; continue }
                if ($d -eq '$' -and $j + 1 -lt $n -and $Text[$j + 1] -eq '(') {
                    $close = Find-ClosingParenthesis $Text ($j + 2)
                    $nested.Add($Text.Substring($j + 2, $close - $j - 2))
                    [void]$word.Append($Text.Substring($j, [Math]::Min($close + 1, $n) - $j))
                    $j = $close + 1
                    continue
                }
                if ($d -eq '`' -and $Shell -eq 'bash') {
                    $close = $Text.IndexOf('`', $j + 1)
                    if ($close -gt $j) { $nested.Add($Text.Substring($j + 1, $close - $j - 1)); $j = $close + 1; continue }
                }
                [void]$word.Append($d); $j++
            }
            $inWord = $true; $wordQuoted = $true
            $i = $j + 1
            continue
        }
        if ($c -eq '<' -and $next -eq '#' -and $Shell -ne 'bash') {
            $end = $Text.IndexOf('#>', $i + 2)
            $i = if ($end -lt 0) { $n } else { $end + 2 }
            continue
        }
        if ($c -eq '#' -and -not $inWord) {
            $end = $Text.IndexOf([char]10, $i)
            $i = if ($end -lt 0) { $n } else { $end }
            continue
        }
        if ($c -eq '<' -and $next -eq '<' -and $Shell -ne 'powershell') {
            $m = [regex]::Match($Text.Substring($i), '^<<-?[ \t]*(\\?)([''"]?)([A-Za-z_]\w*)\2')
            if ($m.Success) {
                . $endWord
                $heredocs.Add(@{ Tag = $m.Groups[3].Value; Literal = [bool]($m.Groups[1].Value + $m.Groups[2].Value); Command = $commands.Count })
                $i += $m.Length
                continue
            }
        }
        # Line continuation.
        if (($c -eq '\' -or $c -eq '`') -and ($next -eq "`n" -or ($next -eq "`r" -and $i + 2 -lt $n -and $Text[$i + 2] -eq "`n"))) {
            . $endWord
            $i += if ($next -eq "`r") { 3 } else { 2 }
            continue
        }
        if ($c -eq '`' -and $Shell -eq 'powershell') {
            if ($i + 1 -lt $n) { [void]$word.Append($next); $inWord = $true }
            $i += 2
            continue
        }
        if ($c -eq ' ' -or $c -eq "`t" -or $c -eq "`r" -or $c -eq ',') {
            if ($c -eq ',' -and $inWord) { [void]$word.Append($c) }
            else {
                if ($inWord) { . $endWord }
                while ($i + 1 -lt $n -and ($Text[$i + 1] -eq ' ' -or $Text[$i + 1] -eq "`t")) { $i++ }
            }
            $i++
            continue
        }
        if ($c -eq "`n" -or ";|&(){}``".IndexOf($c) -ge 0) {
            . $endWord
            . $endCommand
            if ($c -eq '&' -and $next -ne '&') { $called = $true }
            if ($c -eq '&' -and $next -eq '&') { $i++ }
            $i++
            if ($c -eq "`n" -and $heredocs.Count -gt 0) {
                foreach ($h in $heredocs) {
                    $rest = $Text.Substring($i)
                    $close = [regex]::Match($rest, "(?m)^[ \t]*$($h.Tag)[ \t]*\r?$")
                    $body = if ($close.Success) { $rest.Substring(0, $close.Index) } else { $rest }
                    $owner = [Math]::Min($h.Command, $commands.Count - 1)
                    if ($owner -ge 0) { $commands[$owner].Heredoc = $body }
                    if (-not $h.Literal) { foreach ($m in [regex]::Matches($body, '\$\(')) { $s = $m.Index + 2; $nested.Add($body.Substring($s, (Find-ClosingParenthesis $body $s) - $s)) } }
                    $i += if ($close.Success) { $close.Index + $close.Length } else { $rest.Length }
                }
                $heredocs.Clear()
            }
            continue
        }
        [void]$word.Append($c); $inWord = $true
        $i++
    }
    . $endWord
    . $endCommand
    foreach ($inner in $nested) { foreach ($cmd in (Split-ShellCommand $inner $Shell)) { $commands.Add($cmd) } }
    return $commands.ToArray()
}

function Get-CommandName {
    param([string]$Word)
    $leaf = @($Word -split '[\\/]')[-1]
    return ($leaf -replace '(?i)\.(exe|cmd)$', '').ToLowerInvariant()
}

# Reasons that apply to one command, plus the script files it runs. Returns @{ Reason; Scripts }.
function Test-OneCommand {
    param($Command, [string]$Shell, $Config, [int]$Depth)
    $none = @{ Reason = $null; Scripts = @() }
    $words = @($Command.Words)
    $variables = $Config.Variables
    $next = { param($index) if ($index + 1 -lt $words.Count) { $words[$index + 1] } else { '' } }
    $tamper = @{ Reason = 'guard-environment: the variables that mark AI sessions and the gateway are never changed.'; Scripts = @() }
    $direct = @{ Reason = 'direct-git'; Scripts = @() }

    # Skip assignments and prefix words to reach the word that is really started.
    $k = 0
    $prefixed = $false
    while ($k -lt $words.Count) {
        $w = $words[$k]
        # "NAME=value" (case sensitive) or "$env:NAME = value"; a hashtable key such as "opencode = @{}" is neither.
        if ($w -cmatch "^($variables)\+?=" -or $w -match "^\`$env:($variables)\+?=" -or ($w -match "^\`$env:($variables)$" -and (& $next $k) -match '^\+?=')) { return $tamper }
        if (-not $Command.Quoted[$k] -and $w -match '^[A-Za-z_]\w*=') { $k++; continue }
        if ($w -match '^\$[\w:]+$' -and $k + 1 -lt $words.Count -and $words[$k + 1] -match '^[-+]?=') { $k += 2; continue }
        $name = Get-CommandName $w
        if ($script:PrefixWords -contains $name) {
            if ($name -eq 'env') {
                for ($j = $k + 1; $j -lt $words.Count - 1; $j++) { if ($words[$j] -ceq '-u' -and $words[$j + 1] -match "^($variables)$") { return $tamper } }
            }
            $k++
            $prefixed = $true
            while ($k -lt $words.Count -and ($words[$k].StartsWith('-') -or ($prefixed -and $words[$k] -match '^(\d+[smhd]?|\{\})$'))) { $k++ }
            continue
        }
        break
    }
    if ($k -ge $words.Count) { return $none }
    $head = $words[$k]
    $name = Get-CommandName $head
    $tail = @()
    if ($k + 1 -lt $words.Count) { $tail = @($words[($k + 1)..($words.Count - 1)]) }
    $joined = $tail -join ' '

    # In PowerShell a quoted word that is not called with & is only a value.
    if ($Shell -eq 'powershell' -and $Command.Quoted[$k] -and -not $Command.Called -and -not $prefixed) { return $none }
    if ($Shell -eq 'powershell' -and $tail.Count -gt 0 -and $tail[0] -match '^[-+]?=') { return $none }

    if ($name -match '^(git|git-receive-pack|git-upload-pack)$') { return $direct }
    for ($j = 0; $j -lt $tail.Count - 1; $j++) { if ($tail[$j] -match '^-exec(dir)?$' -and (Get-CommandName $tail[$j + 1]) -eq 'git') { return $direct } }

    if (@('export', 'unset', 'set', 'setx', 'declare', 'remove-item', 'ri', 'rm', 'del', 'clear-item', 'cli', 'set-item', 'si', 'new-item', 'ni', 'clear-variable', 'set-content', 'remove-itemproperty') -contains $name) {
        if (@($tail | Where-Object { $_ -match "^(?i)((\`$)?env:[\\/]?)?($variables)(=.*)?$" }).Count -gt 0) { return $tamper }
    }
    if (@('alias', 'set-alias', 'new-alias', 'sal', 'nal') -contains $name) {
        if (@($tail | Where-Object { $_ -match '(?i)(^|=)(.*[\\/])?git(\.exe)?(\s|$)' }).Count -gt 0) { return $direct }
    }
    if ($name -eq 'gh' -and $tail.Count -ge 2) {
        if (($tail[0] -eq 'pr' -and $tail[1] -match '^(create|merge|close|edit|reopen|ready)$') -or ($tail[0] -eq 'repo' -and $tail[1] -notmatch '^(view|list|clone)$') -or
            ($tail[0] -eq 'api' -and $joined -match '(?i)(^|\s)(-X|--method)[ =]*(POST|PUT|PATCH|DELETE)|(^|\s)(-f|-F|--field|--raw-field|--input)(\s|=)')) {
            return @{ Reason = 'pull-request-write: pull requests are created with the workspace PR script, only when the user asks.'; Scripts = @() }
        }
    }
    if (@('curl', 'wget', 'invoke-restmethod', 'irm', 'invoke-webrequest', 'iwr', 'http') -contains $name) {
        if ($joined -match '(?i)api\.(bitbucket\.org|github\.com)' -and
            $joined -match '(?i)(^|\s)(-X\s*|--request[ =]|-Method[ :]\s*)(POST|PUT|PATCH|DELETE)|(^|\s)(-d|--data(-\w+)?|--json|-F|--form|-Body|-T|--upload-file)(\s|=|$)') {
            return @{ Reason = 'pull-request-write: writing to the Bitbucket or GitHub API is only done by the workspace PR script.'; Scripts = @() }
        }
    }

    # Wrappers that run text as a command.
    $inner = $null
    $innerShell = $Shell
    $scripts = @()
    $scriptPattern = $script:ScriptPattern
    if (@('bash', 'sh', 'zsh', 'dash') -contains $name) {
        for ($j = 0; $j -lt $tail.Count - 1; $j++) { if ($tail[$j] -cmatch '^-[a-z]*c$') { $inner = $tail[$j + 1]; $innerShell = 'bash'; break } }
        if (-not $inner) { $scripts = @($tail | Where-Object { -not $_.StartsWith('-') } | Select-Object -First 1) }
        if (-not $inner -and $Command.Heredoc) { $inner = $Command.Heredoc; $innerShell = 'bash' }
    }
    elseif (@('pwsh', 'powershell') -contains $name) {
        $innerShell = 'powershell'
        for ($j = 0; $j -lt $tail.Count; $j++) {
            $flag = $tail[$j]
            if ($flag -notmatch '^[-/]') { if ($flag -match $scriptPattern) { $scripts = @($flag) } else { $inner = @($tail | Select-Object -Skip $j) -join ' ' }; break }
            $f = $flag.Substring(1).ToLowerInvariant()
            if ($f -and 'file'.StartsWith($f)) { $scripts = @($tail[$j + 1]); break }
            if ($f -and 'command'.StartsWith($f)) { $inner = @($tail | Select-Object -Skip ($j + 1)) -join ' '; break }
            if ($f -eq 'ec' -or ($f -and 'encodedcommand'.StartsWith($f))) {
                try { $inner = [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String($tail[$j + 1])) }
                catch { return @{ Reason = 'encoded-command: this encoded command cannot be checked.'; Scripts = @() } }
                break
            }
            if (@('executionpolicy', 'ep', 'ex', 'windowstyle', 'w', 'workingdirectory', 'wd', 'version', 'v', 'inputformat', 'outputformat') -contains $f) { $j++ }
        }
        if (-not $inner -and -not $scripts -and $Command.Heredoc) { $inner = $Command.Heredoc }
    }
    elseif ($name -eq 'cmd') {
        for ($j = 0; $j -lt $tail.Count; $j++) { if ($tail[$j] -match '^/{1,2}[ck]$') { $inner = @($tail | Select-Object -Skip ($j + 1)) -join ' '; $innerShell = 'unknown'; break } }
    }
    elseif (@('eval', 'iex', 'invoke-expression', 'wsl') -contains $name) { $inner = @($tail | Where-Object { $_ -notmatch '^-(Command|e)$' }) -join ' ' }
    elseif (@('start-process', 'saps') -contains $name) {
        $inner = @($tail | Where-Object { $_ -notmatch '^-(FilePath|ArgumentList|Args|Wait|NoNewWindow|PassThru|WindowStyle|Hidden|Normal)$' }) -join ' '
        $innerShell = 'unknown'
    }
    elseif ($name -match '^(python3?|py|node|deno|bun|ruby|perl)$') {
        $code = $null
        for ($j = 0; $j -lt $tail.Count - 1; $j++) { if ($tail[$j] -cmatch '^(-c|-e|-p|--eval|--print)$') { $code = $tail[$j + 1]; break } }
        if (-not $code -and $Command.Heredoc) { $code = $Command.Heredoc }
        if ($code) { if (Test-CodeRunsGit $code) { return $direct } }
        else { $scripts = @($tail | Where-Object { -not $_.StartsWith('-') } | Select-Object -First 1) }
    }
    elseif ($name -eq 'source' -or $head -eq '.') { $scripts = @($tail | Select-Object -First 1) }
    elseif ($head -match $scriptPattern) { $scripts = @($head) }

    if ($inner -and $Depth -lt 4) {
        $found = Test-CommandText $inner $innerShell $Config ($Depth + 1)
        if ($found.Reason) { return $found }
        $scripts = @($scripts) + @($found.Scripts)
    }
    $runnable = @(foreach ($s in $scripts) { if ($s -and $s -match $scriptPattern) { $s } })
    return @{ Reason = $null; Scripts = $runnable }
}

# True when Python, JavaScript or similar source starts git.
function Test-CodeRunsGit {
    param([string]$Code)
    return $Code -match '(?i)["''`]\s*(?:[^"''`\s]*[\\/])?git(?:\.exe)?(?:\s+[^"''`]*)?["''`]\s*[,\]\)]|(?i)\b(?:system|popen|exec|execSync|spawn|spawnSync|execFile|execFileSync|run|call|check_output|check_call|Popen)\s*\(\s*f?["''`]\s*git[\s"''`]'
}

# Checks command text. Returns @{ Reason; Scripts }.
function Test-CommandText {
    param([string]$Text, [string]$Shell, $Config, [int]$Depth = 0)
    if ($Text -match '(?i)(Process(StartInfo)?\]?(::|\.)(Start|new)\s*\(\s*|ProcessStartInfo\s+)["'']([^"'']*[\\/])?git(\.exe)?["'']') {
        return @{ Reason = 'direct-git'; Scripts = @() }
    }
    if ($Text -match "(?i)SetEnvironmentVariable\s*\(\s*[`"']($($Config.Variables))[`"']") {
        return @{ Reason = 'guard-environment: the variables that mark AI sessions and the gateway are never changed.'; Scripts = @() }
    }
    $scripts = @()
    foreach ($command in (Split-ShellCommand $Text $Shell)) {
        $found = Test-OneCommand $command $Shell $Config $Depth
        if ($found.Reason) { return $found }
        $scripts += @($found.Scripts)
    }
    return @{ Reason = $null; Scripts = $scripts }
}

function ConvertTo-GuardPath {
    param([string]$Path, [string]$BaseDir)
    $p = $Path -replace '\\', '/'
    if ($p -match '^/([A-Za-z])(/.*)?$') { $p = "$($Matches[1]):$(if ($Matches[2]) { $Matches[2] } else { '/' })" }
    if (-not [IO.Path]::IsPathRooted($p)) { $p = "$(($BaseDir -replace '\\', '/').TrimEnd('/'))/$p" }
    return ([IO.Path]::GetFullPath($p) -replace '\\', '/')
}

# $null when the script file may run, otherwise the reason.
function Test-ScriptFile {
    param([string]$Name, [string[]]$Folders, $Config)
    foreach ($folder in $Folders) {
        try { $full = ConvertTo-GuardPath $Name $folder } catch { continue }
        if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { continue }
        $relative = if ($full.StartsWith("$($Config.Root)/", [StringComparison]::OrdinalIgnoreCase)) { $full.Substring($Config.Root.Length + 1) } else { $full }
        if (@($Config.Policy.trustedScripts | Where-Object { $relative -match "(?i)$_" }).Count -gt 0) { continue }
        if ((Get-Item -LiteralPath $full).Length -gt 5MB) { return "script-content: '$Name' is too large to check." }
        $content = [IO.File]::ReadAllText($full)
        if ($full -match '(?i)\.(py|pyw|js|mjs|cjs)$') { $runs = Test-CodeRunsGit $content }
        else {
            $shell = if ($full -match '(?i)\.(ps1|psm1)$') { 'powershell' } elseif ($full -match '(?i)\.(sh|bash)$') { 'bash' } else { 'unknown' }
            # Depth 3: wrappers inside the file are followed once, scripts it starts are not.
            $runs = [bool](Test-CommandText $content $shell $Config 3).Reason
        }
        if ($runs) { return "script-content: '$relative' starts git (or a blocked command) itself. Scripts use Invoke-GatedGit or the gateway script." }
    }
    return $null
}

# $null when the command may run, otherwise the reason.
function Test-GitGuardCommand {
    param([string]$Command, [string]$Shell, [string]$Cwd, $Config)
    if ([string]::IsNullOrWhiteSpace($Command)) { return $null }
    $found = Test-CommandText $Command $Shell $Config 0
    if ($found.Reason) { return $found.Reason }
    $base = if ($Cwd) { $Cwd } else { $Config.Root }
    $moves = '(?i)(?<![\w.-])(?:cd|pushd|sl|Set-Location|Push-Location)\s+(?:-(?:Literal)?Path\s+)?["'']?([^\s"'';|&]+)'
    $folders = @($base, $Config.Root) + @(foreach ($m in [regex]::Matches($Command, $moves)) {
            try { ConvertTo-GuardPath $m.Groups[1].Value $base } catch { continue }
        })
    foreach ($name in @($found.Scripts | Select-Object -Unique)) {
        $reason = Test-ScriptFile $name $folders $Config
        if ($reason) { return $reason }
    }
    return $null
}

# Reads the payload of any supported client. Returns @{ Tool; Command; Cwd; Shell }.
function Read-GitGuardPayload {
    param($Payload)
    $tool = ''
    $arguments = $null
    if ($Payload.toolCall) { $tool = [string]$Payload.toolCall.name; $arguments = $Payload.toolCall.args }
    elseif ($Payload.tool_name) { $tool = [string]$Payload.tool_name; $arguments = $Payload.tool_input }
    elseif ($Payload.toolName) { $tool = [string]$Payload.toolName; $arguments = $Payload.toolArgs }
    else { $arguments = $Payload }
    if ($arguments -is [string] -and $arguments.TrimStart().StartsWith('{')) { $arguments = $arguments | ConvertFrom-Json }
    $command = @($arguments.command, $arguments.CommandLine, $arguments.cmd | Where-Object { $_ }) | Select-Object -First 1
    if ($command -is [array]) { $command = $command -join ' ' }
    $cwd = @($arguments.Cwd, $arguments.workdir, $arguments.dir_path, $Payload.cwd, @($Payload.workspacePaths)[0] | Where-Object { $_ }) | Select-Object -First 1
    $shell = switch -CaseSensitive ($tool) { 'PowerShell' { 'powershell' } 'powershell' { 'powershell' } 'mcp__terminal__run_in_terminal' { 'powershell' } default { 'unknown' } }
    # Claude reports its two shells by name; other clients use "Bash" or similar for whatever shell the system has.
    if ($tool -ceq 'Bash' -and $script:GuardClient -eq 'claude') { $shell = 'bash' }
    return @{ Tool = $tool; Command = [string]$command; Cwd = [string]$cwd; Shell = $shell }
}

# Processes one hook payload. Returns @{ ExitCode; StdOut; StdErr }.
function Invoke-GitGuard {
    param([string]$RawJson, [string]$Client = 'claude', [string]$Root = (Join-Path $PSScriptRoot '..\..'))
    $script:GuardClient = $Client
    $reason = $null
    try {
        $payload = $RawJson.TrimStart([char]0xFEFF) | ConvertFrom-Json
        $config = Get-GitGuardConfig -Root $Root
        $call = Read-GitGuardPayload $payload
        if (-not $call.Tool -or $script:ShellTools -ccontains $call.Tool) {
            $reason = Test-GitGuardCommand $call.Command $call.Shell $call.Cwd $config
        }
        if ($reason) {
            if ($reason -eq 'direct-git') { $reason = 'direct-git: AI sessions never start git themselves.' }
            $reason = "[git-guard] BLOCKED - $reason Run git through the gateway: pwsh -NoProfile -File $($config.Root)/ai/tools/git/Invoke-Git.ps1 -C <repo dir> <git command> ... (ai/rules/git-gateway.md). Do not rewrite the command to get around this."
        }
    }
    catch { $reason = "[git-guard] hook failed, call blocked: $($_.Exception.Message)" }

    $result = @{ ExitCode = 0; StdOut = ''; StdErr = '' }
    switch ($Client) {
        'cursor' {
            $result.StdOut = if ($reason) { @{ permission = 'deny'; user_message = $reason; agent_message = $reason } | ConvertTo-Json -Compress } else { '{"permission":"allow"}' }
        }
        'agy' {
            $result.StdOut = if ($reason) { @{ decision = 'deny'; reason = $reason } | ConvertTo-Json -Compress } else { '{"decision":"allow"}' }
        }
        'copilot' {
            if ($reason) { $result.ExitCode = 2; $result.StdErr = $reason; $result.StdOut = @{ permissionDecision = 'deny'; permissionDecisionReason = $reason } | ConvertTo-Json -Compress }
        }
        default { if ($reason) { $result.ExitCode = 2; $result.StdErr = $reason } }
    }
    return $result
}

if ($MyInvocation.InvocationName -ne '.') {
    $r = Invoke-GitGuard -RawJson ([Console]::In.ReadToEnd()) -Client $Client
    if ($r.StdOut) { [Console]::Out.WriteLine($r.StdOut) }
    if ($r.StdErr) { [Console]::Error.WriteLine($r.StdErr) }
    exit $r.ExitCode
}
