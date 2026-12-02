# Pre-tool hook enforcing the fast-build worktree rule (ai/rules/build-test.md + <projectSkillsDir>/fast-build/SKILL.md).
# - Activates only when the workspace project has a fast-build skill under projectSkillsDir.
# - BLOCKS direct dotnet build/test/msbuild/publish/run or msbuild commands targeting <reposDir>/<Repo>
#   or <worktreesDir>/wt-<Repo>/<non-fast-build> (including via PowerShell $var assignments or cd/Set-Location).
# - ALLOWS builds inside <worktreesDir>/wt-<Repo>/fast-build, fast-build-*, or migration-*, paths outside
#   the wrapped project repos (e.g. Test/ or workspace tools), and the explicit hotfix build wrapper script.
# - Fails closed on internal error. Dot-source for tests; run directly as a hook to process stdin.
# -Client selects payload/response format: claude, codex, copilot, cursor, gemini, agy.
# Keep compatible with Windows PowerShell 5.1.
param([string]$Client = 'claude')

$script:ShellTools = @('Bash', 'bash', 'PowerShell', 'powershell', 'Monitor', 'mcp__terminal__run_in_terminal', 'run_shell_command', 'run_command', 'shell')

function Get-BuildGuardConfig {
    param([string]$Root = (Join-Path $PSScriptRoot '..\..'))
    $rootPath = [IO.Path]::GetFullPath($Root)
    $projectPath = Join-Path $rootPath 'ai\project.json'
    if (-not (Test-Path -LiteralPath $projectPath)) {
        return @{ Enabled = $false; Root = ($rootPath -replace '\\', '/').TrimEnd('/') }
    }
    $project = Get-Content -Raw -Encoding UTF8 -LiteralPath $projectPath | ConvertFrom-Json
    $skillsDir = ([string]$project.projectSkillsDir -replace '\\', '/').Trim('/')
    $fastBuildSkill = if ($skillsDir) { Join-Path $rootPath ($skillsDir -replace '/', '\') | Join-Path -ChildPath 'fast-build\SKILL.md' } else { '' }
    $enabled = [bool]($fastBuildSkill -and (Test-Path -LiteralPath $fastBuildSkill))
    $reposDir = ([string]$project.paths.reposDir -replace '\\', '/').Trim('/')
    if (-not $reposDir) { $reposDir = 'src' }
    $worktreesDir = ([string]$project.paths.worktreesDir -replace '\\', '/').Trim('/')
    if (-not $worktreesDir) { $worktreesDir = 'worktree' }
    $repos = @($project.repos | Where-Object { $_ } | ForEach-Object { [string]$_ })
    return @{
        Enabled      = $enabled
        Root         = ($rootPath -replace '\\', '/').TrimEnd('/')
        ReposDir     = $reposDir
        WorktreesDir = $worktreesDir
        SkillsDir    = $skillsDir
        Repos        = $repos
    }
}

function ConvertTo-BuildGuardPath {
    param([string]$Path, [string]$BaseDir)
    $p = $Path.Trim().Trim('"', "'") -replace '\\', '/'
    if ($p -match '^/([A-Za-z])(/.*)?$') { $p = "$($Matches[1]):$(if ($Matches[2]) { $Matches[2] } else { '/' })" }
    if (-not [IO.Path]::IsPathRooted($p)) { $p = "$(($BaseDir -replace '\\', '/').TrimEnd('/'))/$p" }
    return ([IO.Path]::GetFullPath($p) -replace '\\', '/').TrimEnd('/')
}

function Test-BuildPathWithin {
    param([string]$Path, [string]$Dir)
    return $Path.Equals($Dir, [StringComparison]::OrdinalIgnoreCase) -or $Path.StartsWith("$Dir/", [StringComparison]::OrdinalIgnoreCase)
}

# Returns a block reason if $FullPath is inside a protected project checkout or non-fast-build task worktree; $null otherwise.
function Test-ProtectedBuildTarget {
    param([string]$FullPath, $Config)
    $root = $Config.Root
    foreach ($repo in $Config.Repos) {
        $repoFull = "$root/$($Config.ReposDir)/$repo"
        if (Test-BuildPathWithin $FullPath $repoFull) {
            return "main checkout '$($Config.ReposDir)/$repo'"
        }
        $wtRepoFull = "$root/$($Config.WorktreesDir)/wt-$repo"
        if (Test-BuildPathWithin $FullPath $wtRepoFull) {
            $rest = if ($FullPath.Length -gt $wtRepoFull.Length) { $FullPath.Substring($wtRepoFull.Length).TrimStart('/') } else { '' }
            if (-not $rest) {
                return "worktree container '$($Config.WorktreesDir)/wt-$repo'"
            }
            $slot = ($rest -split '/')[0]
            if ($slot -match '^(?i)(fast-build($|-)|migration-)') {
                return $null
            }
            return "task worktree '$($Config.WorktreesDir)/wt-$repo/$slot'"
        }
    }
    return $null
}

# Expands simple PowerShell/shell variable assignments ($wt = "...") found earlier in the command so paths like "$wt\BoApi\..." are resolved.
function Expand-CommandVariables {
    param([string]$Command)
    $vars = @{}
    # PowerShell: $name = "value" or $name = 'value' or $name = bare/path
    foreach ($m in [regex]::Matches($Command, '(?m)\$([A-Za-z_]\w*)\s*=\s*(?:"([^"\r\n]+)"|''([^''\r\n]+)''|([^\s;|&`"''\r\n]+))')) {
        $val = @($m.Groups[2].Value, $m.Groups[3].Value, $m.Groups[4].Value | Where-Object { $_ }) | Select-Object -First 1
        if ($val) { $vars[$m.Groups[1].Value] = $val }
    }
    # POSIX shell: name="value" or name='value'
    foreach ($m in [regex]::Matches($Command, '(?m)(?:^|[;&|\s])([A-Za-z_]\w*)=(?:"([^"\r\n]+)"|''([^''\r\n]+)'')')) {
        $val = @($m.Groups[2].Value, $m.Groups[3].Value | Where-Object { $_ }) | Select-Object -First 1
        if ($val -and -not $vars.ContainsKey($m.Groups[1].Value)) { $vars[$m.Groups[1].Value] = $val }
    }
    $expanded = $Command
    foreach ($k in $vars.Keys) {
        $v = $vars[$k]
        $expanded = $expanded -replace ("\$\{" + [regex]::Escape($k) + "\}"), $v
        $expanded = $expanded -replace ("\$" + [regex]::Escape($k) + "(?![A-Za-z0-9_])"), $v
    }
    return $expanded
}

# True when a command segment directly starts dotnet build/test/msbuild/publish/run or msbuild.
function Test-HasDirectBuildCommand {
    param([string]$Text)
    return ($Text -match '(?i)(?:^|[;&|(\r\n]\s*)(?:&\s*)?(?:["'']?[^\s"'']*[/\\])?(?:dotnet(?:\.exe)?\s+(?:build|test|msbuild|publish|run)\b|msbuild(?:\.exe)?\b)')
}

# Extracts candidate target paths from a command (explicit paths, cd/Set-Location targets, and fallback cwd).
function Get-BuildTargetPaths {
    param([string]$ExpandedCommand, [string]$Cwd, $Config)
    $base = if ($Cwd) { ConvertTo-BuildGuardPath $Cwd $Config.Root } else { $Config.Root }
    $normalized = $ExpandedCommand -replace '\\', '/'

    # Collect directories the command switches into.
    $dirs = New-Object System.Collections.Generic.List[string]
    $dirs.Add($base)
    $moves = '(?i)(?<![\w.-])(?:cd|pushd|sl|Set-Location|Push-Location)\s+(?:-(?:Literal)?Path\s+)?["'']?([^\s"'';|&]+)'
    foreach ($m in [regex]::Matches($normalized, $moves)) {
        try { $dirs.Add((ConvertTo-BuildGuardPath $m.Groups[1].Value $base)) } catch { continue }
    }

    $targets = New-Object System.Collections.Generic.List[string]
    # Any quoted or bare token referencing a project/solution file or a wrapped repo/worktree path.
    $tokenPattern = '"([^"\r\n]+)"|''([^''\r\n]+)''|([^\s"'';|&()<>]+)'
    $repoNames = ($Config.Repos | ForEach-Object { [regex]::Escape($_) }) -join '|'
    $reposDirEsc = [regex]::Escape($Config.ReposDir)
    $wtDirEsc = [regex]::Escape($Config.WorktreesDir)
    $pathHint = "(?i)(?:\.(?:csproj|sln|fsproj|vbproj)$|(?:^|/)$reposDirEsc/(?:$repoNames)(?:/|$)|(?:^|/)$wtDirEsc/wt-(?:$repoNames)(?:/|$))"

    foreach ($m in [regex]::Matches($normalized, $tokenPattern)) {
        $tok = @($m.Groups[1].Value, $m.Groups[2].Value, $m.Groups[3].Value | Where-Object { $_ }) | Select-Object -First 1
        if (-not $tok -or $tok.StartsWith('-') -or $tok -match '^/[A-Za-z]+:') { continue }
        if ($tok -match $pathHint) {
            foreach ($d in @($dirs | Select-Object -Unique)) {
                try { $targets.Add((ConvertTo-BuildGuardPath $tok $d)) } catch { continue }
            }
        }
    }

    # If no explicit project/repo path token was given, the build runs in the active working directory(ies).
    if ($targets.Count -eq 0) {
        foreach ($d in @($dirs | Select-Object -Unique)) { $targets.Add($d) }
    }
    return @($targets | Select-Object -Unique)
}

# $null when the command may run, otherwise the block reason.
function Test-BuildGuardCommand {
    param([string]$Command, [string]$Cwd, $Config)
    if (-not $Config.Enabled) { return $null }
    if ([string]::IsNullOrWhiteSpace($Command)) { return $null }

    $expanded = Expand-CommandVariables $Command
    if (-not (Test-HasDirectBuildCommand $expanded)) { return $null }

    $targets = Get-BuildTargetPaths $expanded $Cwd $Config
    foreach ($t in $targets) {
        $bad = Test-ProtectedBuildTarget $t $Config
        if ($bad) {
            return "Direct dotnet build/test/msbuild in $bad is blocked. Read $($Config.SkillsDir)/fast-build/SKILL.md and build in $($Config.WorktreesDir)/wt-<Repo>/fast-build-<task> via Start-FastBuild.ps1. For a hotfix/prelive branch that diverges from local/fast-build, verify TargetFramework and divergence first, get user approval, and use ai-project/tools/Invoke-HotfixBuild.ps1."
        }
    }
    return $null
}

# Reads payload across supported AI CLIs (same shape as git-guard-hook.ps1).
function Read-BuildGuardPayload {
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
    return @{ Tool = $tool; Command = [string]$command; Cwd = [string]$cwd }
}

# Processes one hook payload. Returns @{ ExitCode; StdOut; StdErr }.
function Invoke-BuildGuard {
    param([string]$RawJson, [string]$Client = 'claude', [string]$Root = (Join-Path $PSScriptRoot '..\..'))
    $reason = $null
    try {
        $payload = $RawJson.TrimStart([char]0xFEFF) | ConvertFrom-Json
        $config = Get-BuildGuardConfig -Root $Root
        $call = Read-BuildGuardPayload $payload
        if (-not $call.Tool -or $script:ShellTools -ccontains $call.Tool) {
            $reason = Test-BuildGuardCommand $call.Command $call.Cwd $config
        }
        if ($reason) {
            $reason = "[build-guard] BLOCKED - $reason Do not work around this hook."
        }
    }
    catch {
        $reason = "[build-guard] hook failed, call blocked: $($_.Exception.Message)"
    }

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
        default {
            if ($reason) { $result.ExitCode = 2; $result.StdErr = $reason }
        }
    }
    return $result
}

if ($MyInvocation.InvocationName -ne '.') {
    $r = Invoke-BuildGuard -RawJson ([Console]::In.ReadToEnd()) -Client $Client
    if ($r.StdOut) { [Console]::Out.WriteLine($r.StdOut) }
    if ($r.StdErr) { [Console]::Error.WriteLine($r.StdErr) }
    exit $r.ExitCode
}
