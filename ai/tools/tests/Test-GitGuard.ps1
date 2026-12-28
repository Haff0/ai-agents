# Tests of the git gateway, the guard hook and the git hooks (ai/rules/git-gateway.md).
# Works on throwaway repos in the temp folder; nothing is pushed anywhere.
# Run: pwsh -NoProfile -File ai/tools/tests/Test-GitGuard.ps1

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..')) -replace '\\', '/'
$gateway = "$root/ai/tools/git/Invoke-Git.ps1"
$hookFile = "$root/ai/hooks/git-guard-hook.ps1"
. "$root/ai/tools/git/lib/GitGateway.ps1"
. $hookFile
$repoName = @((Get-Content -Raw "$root/ai/project.json" | ConvertFrom-Json).repos)[0]

$script:passed = 0
$script:failed = [Collections.Generic.List[string]]::new()
function Assert {
    param([string]$Name, [bool]$Condition, [string]$Detail = '')
    if ($Condition) { $script:passed++ } else { $script:failed.Add("$Name $Detail") }
}

# ---- 1. Guard hook: command text -----------------------------------------------------------------------------------
$guard = Get-GitGuardConfig -Root $root
function Test-Blocked {
    param([string]$Command, [string]$Shell = 'unknown')
    return [bool](Test-GitGuardCommand $Command $Shell $root $guard)
}

$blockedEverywhere = @(
    'git status', 'git push origin main', 'git -C src/any log', 'GIT status', 'git.exe status',
    '/usr/bin/git status', '"C:/Program Files/Git/bin/git.exe" status', 'cd src && git pull', 'ls; git fetch',
    'echo ok | git apply', 'true || git reset --hard', '(git status)', 'x=$(git rev-parse HEAD)', 'echo "$(git rev-parse HEAD)"',
    'GIT_PAGER=cat git log', 'env git status', 'timeout 10 git fetch', 'xargs -n 1 git add', 'find . -name x -exec git rm {} ;',
    'bash -c "git push"', 'sh -lc ''git status''', 'pwsh -NoProfile -Command "git status"', 'powershell -c git status',
    'cmd /c "git status"', 'eval "git status"', 'Invoke-Expression ''git status''', 'Start-Process git -ArgumentList push',
    "bash <<'EOF'`ngit push`nEOF", 'if true; then git commit -m x; fi', 'alias g=git', 'Set-Alias g git',
    'python -c "import subprocess; subprocess.run([''git'', ''push''])"', 'node -e "require(''child_process'').execSync(''git push'')"',
    '[Diagnostics.Process]::Start("git", "push")', 'AI_GIT_GATEWAY=1 pwsh x.ps1', 'export AI_GIT_GATEWAY=1', 'unset CLAUDECODE',
    '$env:AI_GIT_GATEWAY = ''1''', 'Remove-Item env:CLAUDECODE', 'env -u CLAUDECODE bash', '[Environment]::SetEnvironmentVariable("AI_GIT_GATEWAY","1")',
    'gh pr create --fill', 'gh pr merge 12', 'gh api -X POST repos/a/b/pulls', 'curl -X POST https://api.bitbucket.org/2.0/repositories/a/b/pullrequests',
    "git `\`n status"
)
foreach ($c in $blockedEverywhere) { Assert "blocked: $c" (Test-Blocked $c) }

foreach ($c in @('& git status', '& "git" status', '$x = git log', 'git log | Select-Object -First 1', 'if ($a) { git push }', 'foreach ($r in $l) { git -C $r status }', 'g`it status')) {
    Assert "blocked (powershell): $c" (Test-Blocked $c 'powershell')
}
$encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes('git push'))
Assert 'blocked: encoded command' (Test-Blocked "pwsh -EncodedCommand $encoded")
Assert 'blocked (bash): backticks' (Test-Blocked 'echo `git rev-parse HEAD`' 'bash')

$allowed = @(
    "pwsh -NoProfile -File $gateway -C src/any status --short",
    "pwsh -NoProfile -File ai/tools/git/Invoke-Git.ps1 commit -m `"docs: mention git push`"",
    'grep -rn "git push" ai', 'rg "git commit" ai/rules', 'cat .gitignore', 'ls .git', 'echo "run git status yourself"',
    'Write-Output ''git push''', 'dotnet build', 'cat ai/rules/git-gateway.md', 'Get-Content ai-project/skills/git-conventions/SKILL.md',
    "cat <<'EOF' > notes.md`ngit push origin main`nEOF", 'echo x # git push', 'gh pr view 3', 'gh pr list', 'curl https://api.bitbucket.org/2.0/repositories/a/b',
    'echo $env:CLAUDECODE', 'Get-ChildItem env:CLAUDECODE', 'Get-Command git', 'which git'
)
foreach ($c in $allowed) { Assert "allowed: $c" (-not (Test-Blocked $c)) (Test-GitGuardCommand $c 'unknown' $root $guard) }
Assert 'allowed (powershell): quoted value' (-not (Test-Blocked '$names = @(''git'', ''gh'')' 'powershell'))
Assert 'allowed (powershell): here-string' (-not (Test-Blocked "Set-Content a.md @'`ngit push`n'@" 'powershell'))
Assert 'allowed (powershell): hashtable key' (-not (Test-Blocked '$h = @{ git = 1 }' 'powershell'))

# ---- 2. Guard hook: script files and client formats ----------------------------------------------------------------
$temp = Join-Path ([IO.Path]::GetTempPath()) "git-guard-test-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
New-Item -ItemType Directory -Path $temp | Out-Null
$temp = $temp -replace '\\', '/'
try {
    Set-Content "$temp/bad.ps1" "Write-Output 'start'`n& git push"
    Set-Content "$temp/bad.sh" "set -e`ngit commit -m x"
    Set-Content "$temp/bad.py" "import os`nos.system('git push')"
    Set-Content "$temp/good.ps1" "<#`n  git push is only mentioned here`n#>`n# git status`nWrite-Output 'git push'"
    foreach ($c in "pwsh -File $temp/bad.ps1", "bash $temp/bad.sh", "python $temp/bad.py", "& '$temp/bad.ps1'", './bad.ps1') {
        Assert "blocked script: $c" ([bool](Test-GitGuardCommand $c 'powershell' $temp $guard))
    }
    Assert 'allowed script without git' (-not (Test-GitGuardCommand "pwsh -File $temp/good.ps1" 'powershell' $temp $guard))
    Assert 'allowed: reading a script' (-not (Test-GitGuardCommand "cat $temp/bad.ps1" 'bash' $temp $guard))

    $workspaceScripts = @(Get-ChildItem "$root/ai/tools", "$root/ai/hooks", "$root/ai-project/tools", "$root/ai-project/routines", "$root/scripts" -Recurse -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Extension -in '.ps1', '.psm1', '.py', '.sh' -and $_.FullName -notmatch '[\\/](wezterm|node_modules|laya|site-packages|__pycache__)[\\/]' -and $_.Name -ne 'Install-GitGuard.ps1' })
    foreach ($file in $workspaceScripts) {
        $reason = Test-ScriptFile $file.FullName @($root) $guard
        Assert "workspace script uses the gateway: $($file.Name)" (-not $reason) $reason
    }

    $payloads = @{
        claude  = @{ tool_name = 'Bash'; tool_input = @{ command = 'git status' }; cwd = $root }
        codex   = @{ tool_name = 'Bash'; tool_input = @{ command = 'git status' }; cwd = $root }
        copilot = @{ tool_name = 'Bash'; tool_input = @{ command = 'git status' }; cwd = $root }
        cursor  = @{ command = 'git status'; cwd = $root }
        gemini  = @{ tool_name = 'run_shell_command'; tool_input = @{ command = 'git status' }; cwd = $root }
        agy     = @{ toolCall = @{ name = 'run_command'; args = @{ CommandLine = 'git status'; Cwd = $root } } }
    }
    foreach ($client in $payloads.Keys) {
        $json = $payloads[$client] | ConvertTo-Json -Depth 6 -Compress
        foreach ($engine in 'pwsh', 'powershell') {
            if ($engine -eq 'powershell' -and $client -ne 'claude') { continue }
            $out = ($json | & $engine -NoProfile -ExecutionPolicy Bypass -File $hookFile -Client $client 2>&1) -join "`n"
            $code = $LASTEXITCODE
            $ok = switch ($client) {
                'cursor' { $code -eq 0 -and $out -match '"permission":"deny"' }
                'agy' { $code -eq 0 -and $out -match '"decision":"deny"' }
                default { $code -eq 2 -and $out -match 'git-guard' }
            }
            Assert "hook denies for $client ($engine)" $ok "exit $code : $out"
            $ok2 = ($json -replace 'git status', 'dotnet --version') | & $engine -NoProfile -ExecutionPolicy Bypass -File $hookFile -Client $client 2>&1
            $code = $LASTEXITCODE
            $expected = switch ($client) { 'cursor' { '{"permission":"allow"}' } 'agy' { '{"decision":"allow"}' } default { '' } }
            Assert "hook allows for $client ($engine)" ($code -eq 0 -and (($ok2 -join '') -eq $expected)) "exit $code : $ok2"
        }
    }
    Assert 'hook fails closed on bad input' ((Invoke-GitGuard -RawJson 'not json' -Client claude).ExitCode -eq 2)
    Assert 'read tools pass' ((Invoke-GitGuard -RawJson '{"tool_name":"Read","tool_input":{"file_path":"x"}}' -Client claude).ExitCode -eq 0)

    # ---- 3. Gateway policy on a throwaway workspace ----------------------------------------------------------------
    # A copy of the policy files with its own workspace repo, one project repo and a bare "origin".
    $ws = "$temp/ws"
    New-Item -ItemType Directory -Force "$ws/ai/rules", "$ws/ai-project", "$ws/src", "$ws/worktree" | Out-Null
    Copy-Item "$root/ai/project.json" "$ws/ai/project.json"
    Copy-Item "$root/ai/rules/git-guard-policy.json" "$ws/ai/rules/"
    Copy-Item "$root/ai-project/git-policy.json" "$ws/ai-project/"
    $saved = $env:AI_GIT_GATEWAY
    $env:AI_GIT_GATEWAY = '1'
    function G { & git @args 2>&1 | Out-Null }
    $project = "$ws/src/$repoName"
    G init -q -b main $ws
    G init -q --bare -b dev "$temp/origin.git"
    G init -q -b dev $project
    foreach ($r in $ws, $project) { G -C $r config user.email t@example.com; G -C $r config user.name Test; G -C $r config core.hooksPath "$temp/nohooks" }
    Set-Content "$ws/.gitignore" "src/`nworktree/"
    New-Item -ItemType Directory -Force "$project/BoApi" | Out-Null
    Set-Content "$project/BoApi/appsettings.json" '{}'
    Set-Content "$project/a.txt" 'a'
    G -C $project add -A
    G -C $project commit -q -m 'bugfix: YS-1 Seed'
    G -C $project remote add origin "$temp/origin.git"
    G -C $project push -q origin dev
    G -C $project fetch -q origin

    $config = Get-GitGatewayConfig -Root $ws
    function Check { param([string]$Dir, [string[]]$A) return Test-GitInvocation -GitArgs (@('-C', $Dir) + $A) -Cwd $ws -Config $config }
    function Ok { param([string]$Dir, [string[]]$A) $c = Check $Dir $A; Assert "gateway allows: $($A -join ' ')" $c.Allowed $c.Reason }
    function No { param([string]$Dir, [string[]]$A) $c = Check $Dir $A; Assert "gateway denies: $($A -join ' ')" (-not $c.Allowed) }

    # On the protected dev branch.
    foreach ($a in @(@('status', '--short'), @('log', '-n', '3', '--format=%h,%s'), @('diff', '--text'), @('fetch', 'origin'), @('pull', '--ff-only', 'origin', 'dev'),
            @('merge', '--ff-only', 'origin/dev'), @('branch', '--show-current'), @('branch', '-r', '--contains', 'HEAD'), @('config', '--get', 'user.name'),
            @('config', 'user.name'), @('remote', '-v'), @('remote', 'get-url', 'origin'), @('tag', '-l'), @('stash', 'list'), @('worktree', 'list', '--porcelain'),
            @('reflog'), @('symbolic-ref', '--short', 'HEAD'), @('--no-pager', 'log', '-1'))) {
        if ($a[0] -eq '--no-pager') { $c = Test-GitInvocation -GitArgs (@('--no-pager', '-C', $project) + $a[1..($a.Count - 1)]) -Cwd $ws -Config $config; Assert 'gateway allows: --no-pager' $c.Allowed $c.Reason }
        else { Ok $project $a }
    }
    foreach ($a in @(@('commit', '-m', 'bugfix: YS-1 Change'), @('push'), @('push', 'origin', 'dev'), @('push', 'origin', 'HEAD:dev'), @('merge', 'origin/dev'), @('rebase', 'origin/dev'),
            @('reset', '--hard'), @('reset', '--har', 'HEAD'), @('clean', '-fd'), @('update-ref', 'refs/heads/x', 'HEAD'), @('gc'), @('init'), @('clone', 'x'), @('filter-branch'),
            @('config', 'user.name', 'x'), @('config', '--unset', 'user.name'), @('config', '--unse', 'user.name'), @('remote', 'add', 'x', 'y'), @('tag', 'v1'), @('tag', '-d', 'v1'),
            @('stash', 'drop'), @('stash', 'clear'), @('restore', 'a.txt'), @('checkout', '.'), @('checkout', '--', 'a.txt'), @('checkout', 'a.txt'), @('checkout', '-f', 'dev'),
            @('checkout', '-B', 'x'), @('switch', '-C', 'x'), @('branch', '-D', 'dev'), @('branch', '-d', 'dev'), @('branch', '-f', 'x'), @('branch', 'my-branch'), @('checkout', '-b', 'fix/stuff'),
            @('reflog', 'expire', '--all'), @('diff', '--output=x'), @('diff', '--ext-diff'), @('ls-remote', '--upload-pack=x'), @('grep', '-O', 'x'), @('fetch', 'origin', 'dev:dev'),
            @('fetch', 'https://example.com/x.git'), @('pull', '--rebase', 'origin', 'dev'), @('pull', '--rebase=interactive'), @('worktree', 'add', "$temp/outside", 'dev'),
            @('rm', '-f', 'a.txt'), @('mv', '-f', 'a.txt', 'b'), @('submodule', 'update'), @('sparse-checkout', 'unknown'))) { No $project $a }
    No $project @('-c', 'core.hooksPath=x', 'status')
    $c = Test-GitInvocation -GitArgs @('--git-dir', 'x', 'status') -Cwd $ws -Config $config; Assert 'gateway denies --git-dir' (-not $c.Allowed)
    Ok $project @('checkout', '-b', 'bugfix/YS-1-Fix-thing')
    Ok $project @('switch', '-c', 'feature/prelive-YS-2-Story-YS-3-Add-thing')
    Ok $project @('worktree', 'add', "$ws/worktree/wt-$repoName/ys-1", '-b', 'bugfix/YS-1-Fix-thing')
    Ok $project @('worktree', 'add', '--no-track', '-b', 'fast-build-YS-1', "$ws/worktree/wt-$repoName/fb", 'dev')

    # On a task branch.
    G -C $project checkout -q -b bugfix/YS-1-Fix-thing
    Set-Content "$project/a.txt" 'b'
    Ok $project @('add', 'a.txt')
    Ok $project @('add', '-A')
    No $project @('add', '-f', 'a.txt')
    Set-Content "$project/BoApi/appsettings.json" '{ "x": 1 }'
    No $project @('add', '-A')
    No $project @('add', '.')
    No $project @('commit', '-a', '-m', 'bugfix: YS-1 Change')
    No $project @('commit', '-m', 'bugfix: YS-1 Change', '--', 'BoApi/appsettings.json')
    Ok $project @('restore', '--staged', 'a.txt')
    G -C $project checkout -q -- BoApi/appsettings.json
    G -C $project add a.txt
    Ok $project @('commit', '-m', 'bugfix: YS-1 Change')
    Ok $project @('commit', '-m', 'bugfix(prelive): YS-1 (Story YS-3) Change')
    Ok $project @('commit', '-m', 'bugfix: YS-1 Change', '-m', 'Related: YS-5 (blocks)')
    foreach ($m in 'fix stuff', 'bugfix: Change without key', 'fix: YS-1 Change', "bugfix: YS-1 $('x' * 80)", "bugfix: YS-1 Change`n`nLong body",
        "bugfix: YS-1 Change`n`nCo-Authored-By: Claude <noreply@anthropic.com>") { No $project @('commit', '-m', $m) }
    No $project @('commit')
    No $project @('commit', '--no-verify', '-m', 'bugfix: YS-1 Change')
    No $project @('commit', '-n', '-m', 'bugfix: YS-1 Change')
    No $project @('commit', '--author=x', '-m', 'bugfix: YS-1 Change')
    No $project @('commit', '--amend', '--no-edit')
    G -C $project commit -q -m 'bugfix: YS-1 Change'
    Ok $project @('commit', '--amend', '--no-edit')
    Ok $project @('reset', '--soft', 'HEAD~1')
    No $project @('reset', 'HEAD~1')
    Ok $project @('push', '-u', 'origin', 'bugfix/YS-1-Fix-thing')
    Ok $project @('push')
    Ok $project @('push', '--dry-run')
    foreach ($a in @(@('push', '-f'), @('push', '--force'), @('push', '--no-verify'), @('push', 'origin', '+bugfix/YS-1-Fix-thing'), @('push', 'origin', ':dev'),
            @('push', '--delete', 'origin', 'x'), @('push', '--mirror'), @('push', '--tags'), @('push', 'other', 'bugfix/YS-1-Fix-thing'),
            @('push', 'origin', 'bugfix/YS-1-Fix-thing:master'), @('push', 'origin', 'bugfix/YS-1-Fix-thing:my-branch'))) { No $project $a }
    G -C $project commit -q --allow-empty -m 'no message'
    No $project @('push', 'origin', 'bugfix/YS-1-Fix-thing')
    G -C $project reset -q --soft HEAD~1
    G -C $project branch -q local/fast-build
    No $project @('push', 'origin', 'local/fast-build')
    Ok $project @('branch', '-D', 'local/fast-build')
    No $project @('branch', '-D', 'bugfix/YS-1-Fix-thing')
    Ok $project @('config', 'branch.fast-build-YS-1.pushRemote', 'no-push-local-branch')
    No $project @('config', 'branch.dev.pushRemote', 'no-push-local-branch')

    # Worktree removal with --force only when nothing real would be lost.
    $wt = "$ws/worktree/wt-$repoName/ys-9"
    G -C $project worktree add -q -b bugfix/YS-9-Other $wt dev
    New-Item -ItemType Directory -Force "$wt/.vscode" | Out-Null
    Set-Content "$wt/.vscode/s.json" '{}'
    Ok $project @('worktree', 'remove', '--force', $wt)
    Set-Content "$wt/new.txt" 'x'
    No $project @('worktree', 'remove', '--force', $wt)

    # Per-repo rules of the project (optional script).
    $context = @{ Kind = 'project'; Name = 'custom-repo' }
    $base = Get-GitRules $context $config
    New-Item -ItemType Directory -Force "$ws/ai-project/tools/git" | Out-Null
    Set-Content "$ws/ai-project/tools/git/GitGateway.ps1" @'
param([string]$Repo, [hashtable]$Rules)
if ($Repo -eq 'custom-repo') { @{ CommitPattern = '^custom: '; Protected = @() } }
'@
    $custom = Get-GitRules $context $config
    Assert 'project script replaces a naming rule' ($custom.CommitPattern -eq '^custom: ')
    Assert 'project script cannot drop protected branches' (($custom.Protected -join ',') -eq ($base.Protected -join ','))
    $other = Get-GitRules @{ Kind = 'project'; Name = 'other-repo' } $config
    Assert 'project script leaves other repos alone' ($other.CommitPattern -eq $base.CommitPattern)
    Remove-Item -LiteralPath "$ws/ai-project/tools/git/GitGateway.ps1"

    # Workspace repo.
    G -C $ws add -A
    Ok $ws @('commit', '-m', 'docs: update rules')
    No $ws @('commit', '-m', "docs: x`n`nGenerated with [Claude Code]")
    G -C $ws commit -q -m 'docs: update rules'
    Ok $ws @('push', 'origin', 'main')
    No $ws @('push', 'origin', 'main:other')
    Ok $ws @('pull', '--rebase', 'origin', 'main')
    Ok $ws @('pull', '--rebase', '--autostash', 'origin', 'main')
    Ok $ws @('rebase', '--abort')

    # ---- 4. Git hooks (second layer) -------------------------------------------------------------------------------
    $guardNames = @($config.Generic.protectedEnvironmentVariables | Where-Object { $_ -ne 'AI_GIT_GATEWAY' })
    $shellText = Get-Content -Raw "$root/ai/hooks/git/ai-session-guard.sh"
    Assert 'git hook variable list matches the policy' (@($guardNames | Where-Object { $shellText -notmatch "(?<![A-Z_])$_(?![A-Z_])" }).Count -eq 0)
    $environment = @{}
    foreach ($name in $guardNames) { $environment[$name] = [Environment]::GetEnvironmentVariable($name); [Environment]::SetEnvironmentVariable($name, $null) }
    try {
        G -C $project config core.hooksPath "$root/ai/hooks/git"
        $env:AI_GIT_GATEWAY = $null
        & git -C $project branch person-branch 2>&1 | Out-Null
        Assert 'git hook lets a person change refs' ($LASTEXITCODE -eq 0)
        foreach ($name in 'CLAUDECODE', 'CODEX_THREAD_ID', 'CURSOR_AGENT', 'COPILOT_CLI', 'OPENCODE', 'GEMINI_CLI', 'ANTIGRAVITY_CONVERSATION_ID') {
            [Environment]::SetEnvironmentVariable($name, '1')
            $out = & git -C $project branch "ai-$name" 2>&1
            Assert "git hook blocks a ref change with $name" ($LASTEXITCODE -ne 0) "$out"
            $out = & git -C $project push origin person-branch 2>&1
            Assert "git hook blocks a push with $name" ($LASTEXITCODE -ne 0) "$out"
            $out = & git -C $project status --short 2>&1
            Assert "reading still works with $name" ($LASTEXITCODE -eq 0) "$out"
            [Environment]::SetEnvironmentVariable($name, $null)
        }
        $env:CLAUDECODE = '1'
        $env:AI_GIT_GATEWAY = $null
        & pwsh -NoProfile -File $gateway -C $root status --short 2>&1 | Out-Null
        Assert 'gateway runs a command' ($LASTEXITCODE -eq 0)
        Invoke-GatedGit -Root $project -GitArgs @('stash', 'list') 2>&1 | Out-Null
        Assert 'scripts run through the gateway' ($LASTEXITCODE -eq 0)
        $env:AI_GIT_GATEWAY = '1'
        & git -C $project branch gateway-branch 2>&1 | Out-Null
        Assert 'git hook lets the gateway change refs' ($LASTEXITCODE -eq 0)
    }
    finally { foreach ($name in $environment.Keys) { [Environment]::SetEnvironmentVariable($name, $environment[$name]) } }
    $env:AI_GIT_GATEWAY = $saved

    # ---- 5. Gateway process ----------------------------------------------------------------------------------------
    $out = (& pwsh -NoProfile -File $gateway -C $root log -n 1 '--format=%h,%s' -- ai 2>&1) -join "`n"
    Assert 'gateway keeps "--" and commas' ($LASTEXITCODE -eq 0 -and $out -match '^[0-9a-f]{7,},') $out
    $out = (& pwsh -NoProfile -File $gateway -C $root push --force origin main 2>&1) -join "`n"
    Assert 'gateway process denies with exit 3' ($LASTEXITCODE -eq 3 -and $out -match 'DENIED') $out
    $out = (& pwsh -NoProfile -Command "& '$gateway' status" 2>&1) -join "`n"
    Assert 'gateway refuses an in-session call' ($out -match 'start it as its own process') $out
}
finally {
    Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
}

"passed: $($script:passed)  failed: $($script:failed.Count)"
$script:failed | ForEach-Object { "FAIL: $_" }
if ($script:failed.Count -gt 0) { exit 1 }
