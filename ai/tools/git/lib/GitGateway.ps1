# Core of the git gateway (ai/rules/git-gateway.md): validation of one git command line and gated execution.
# Dot-source this file. Scripts call Invoke-GatedGit; AI sessions run ai/tools/git/Invoke-Git.ps1.
# Keep it compatible with Windows PowerShell 5.1.

$script:GitGatewayRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..\..'))

$script:GitReadVerbs = @('status', 'log', 'diff', 'show', 'rev-parse', 'rev-list', 'ls-files', 'ls-tree', 'ls-remote', 'cat-file',
    'merge-base', 'blame', 'annotate', 'describe', 'shortlog', 'grep', 'for-each-ref', 'name-rev', 'cherry', 'check-ignore',
    'check-attr', 'count-objects', 'diff-tree', 'diff-index', 'diff-files', 'show-ref', 'var', 'version', 'range-diff', 'whatchanged')

function Get-GitGatewayConfig {
    param([string]$Root = $script:GitGatewayRoot)
    $rootPath = [IO.Path]::GetFullPath($Root)
    $project = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $rootPath 'ai\project.json') | ConvertFrom-Json
    $generic = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $rootPath 'ai\rules\git-guard-policy.json') | ConvertFrom-Json
    $local = $null
    if ($project.gitPolicyFile) {
        # A named policy file that is missing or broken stops everything (fail closed).
        $local = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $rootPath $project.gitPolicyFile) | ConvertFrom-Json
    }
    return @{
        Root         = ($rootPath -replace '\\', '/').TrimEnd('/')
        ReposDir     = ([string]$project.paths.reposDir).Trim('/', '\')
        WorktreesDir = ([string]$project.paths.worktreesDir).Trim('/', '\')
        Generic      = $generic
        Local        = $local
    }
}

# Read-only helper used by the checks themselves.
function Get-GitFact {
    param([string]$Dir, [string[]]$Query)
    # Windows PowerShell turns redirected git warnings into errors under "Stop".
    $ErrorActionPreference = 'Continue'
    $out = & git -C $Dir @Query 2>$null
    return [pscustomobject]@{ Code = $LASTEXITCODE; Lines = @($out | ForEach-Object { "$_" }) }
}

function Test-AnyPattern {
    param([string]$Text, $Patterns, [switch]$IgnoreCase)
    foreach ($p in @($Patterns)) {
        if (-not $p) { continue }
        if ($IgnoreCase) { if ($Text -match $p) { return $true } }
        elseif ($Text -cmatch $p) { return $true }
    }
    return $false
}

function ConvertTo-GatewayPath {
    param([string]$Path, [string]$BaseDir)
    $p = $Path -replace '\\', '/'
    if ($p -match '^/([A-Za-z])(/.*)?$') { $p = "$($Matches[1]):$(if ($Matches[2]) { $Matches[2] } else { '/' })" }
    if (-not [IO.Path]::IsPathRooted($p)) { $p = "$(($BaseDir -replace '\\', '/').TrimEnd('/'))/$p" }
    return ([IO.Path]::GetFullPath($p) -replace '\\', '/').TrimEnd('/')
}

function Get-GitRepoContext {
    param([string]$Dir, $Config)
    $ctx = @{ Kind = 'none'; Name = ''; Top = ''; Branch = ''; Dir = $Dir }
    $facts = Get-GitFact $Dir @('rev-parse', '--path-format=absolute', '--show-toplevel', '--git-common-dir')
    if ($facts.Code -ne 0 -or $facts.Lines.Count -lt 2) { return $ctx }
    $ctx.Top = ($facts.Lines[0] -replace '\\', '/').TrimEnd('/')
    $common = ($facts.Lines[1] -replace '\\', '/').TrimEnd('/')
    $repos = [regex]::Escape("$($Config.Root)/$($Config.ReposDir)/")
    if ($common -ieq "$($Config.Root)/.git") { $ctx.Kind = 'workspace' }
    elseif ($common -imatch "^$repos([^/]+)/") { $ctx.Kind = 'project'; $ctx.Name = $Matches[1] }
    else { $ctx.Kind = 'other' }
    $branch = Get-GitFact $Dir @('symbolic-ref', '--quiet', '--short', 'HEAD')
    if ($branch.Code -eq 0) { $ctx.Branch = $branch.Lines -join '' }
    return $ctx
}

function Get-GitRules {
    param($Context, $Config)
    $rules = @{ Protected = @(); LocalOnly = @(); NewBranch = @(); NewBranchHint = ''; Relaxed = @(); CommitPattern = ''
        CommitHint = ''; MaxSubject = 0; Forbidden = @(); Ignorable = @(); PushBranches = @()
    }
    if ($Context.Kind -eq 'workspace') {
        $w = $null
        if ($Config.Local) { $w = $Config.Local.workspace }
        if ($w) { $rules.PushBranches = @($w.pushBranches); $rules.MaxSubject = [int]$w.maxSubject }
        else { $rules.PushBranches = @('main') }
        return $rules
    }
    $p = $null
    if ($Context.Kind -eq 'project' -and $Config.Local) { $p = $Config.Local.projects }
    if (-not $p) { $rules.Protected = @($Config.Generic.defaultProtectedBranches); return $rules }
    $rules.Protected = @($p.protectedBranches)
    $rules.LocalOnly = @($p.localOnlyBranches)
    $rules.NewBranch = @($p.newBranchPatterns)
    $rules.NewBranchHint = [string]$p.newBranchHint
    $rules.Relaxed = @($p.relaxedMessageBranches)
    $rules.CommitPattern = [string]$p.commitPattern
    $rules.CommitHint = [string]$p.commitHint
    $rules.MaxSubject = [int]$p.maxSubject
    $rules.Forbidden = @($p.forbiddenFiles)
    $rules.Ignorable = @($p.ignorableStatus)
    if ($Context.Kind -eq 'project') { Merge-ProjectGitRules $rules $Context.Name $Config.Root }
    return $rules
}

# Optional per-repo naming rules of the project. The script gets a copy and only its naming keys are taken back,
# so protected branches, forbidden files and the denied commands cannot be changed by it. A broken script throws.
function Merge-ProjectGitRules {
    param([hashtable]$Rules, [string]$Repo, [string]$Root)
    $path = Join-Path $Root 'ai-project\tools\git\GitGateway.ps1'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return }
    $custom = & $path -Repo $Repo -Rules $Rules.Clone()
    if (-not $custom) { return }
    foreach ($key in 'NewBranch', 'NewBranchHint', 'CommitPattern', 'CommitHint') {
        if ($custom.ContainsKey($key)) { $Rules[$key] = $custom[$key] }
    }
}

# Parses the options of one subcommand against an allowlist, so abbreviated or unknown options are refused.
# $Bool and $Value are space separated option names; "--name=" in $Bool allows the attached-value form.
function Read-GitOptions {
    param([string[]]$Items, [string]$Bool = '', [string]$Value = '')
    $boolSet = @($Bool -split ' ' | Where-Object { $_ })
    $valueSet = @($Value -split ' ' | Where-Object { $_ })
    $r = @{ Error = ''; Flags = @(); Values = @{}; Positionals = @(); Paths = @(); HasDashDash = $false }
    $list = @($Items)
    for ($i = 0; $i -lt $list.Count; $i++) {
        $item = [string]$list[$i]
        if ($item -ceq '--') {
            $r.HasDashDash = $true
            if ($i + 1 -lt $list.Count) { $r.Paths = @($list[($i + 1)..($list.Count - 1)]) }
            break
        }
        if ($item.StartsWith('--')) {
            $eq = $item.IndexOf('=')
            $name = if ($eq -ge 0) { $item.Substring(0, $eq) } else { $item }
            if ($valueSet -ccontains $name) {
                if ($eq -ge 0) { $v = $item.Substring($eq + 1) }
                elseif ($i + 1 -lt $list.Count) { $i++; $v = [string]$list[$i] }
                else { $r.Error = "option '$name' needs a value"; return $r }
                $r.Flags += $name
                $r.Values[$name] = @($r.Values[$name] | Where-Object { $null -ne $_ }) + $v
            }
            elseif (($eq -lt 0 -and $boolSet -ccontains $name) -or ($eq -ge 0 -and $boolSet -ccontains "$name=")) { $r.Flags += $name }
            else { $r.Error = "option '$item' is not allowed through the gateway"; return $r }
            continue
        }
        if ($item.Length -gt 1 -and $item.StartsWith('-')) {
            for ($c = 1; $c -lt $item.Length; $c++) {
                $name = "-$($item[$c])"
                if ($valueSet -ccontains $name) {
                    if ($c + 1 -lt $item.Length) { $v = $item.Substring($c + 1) }
                    elseif ($i + 1 -lt $list.Count) { $i++; $v = [string]$list[$i] }
                    else { $r.Error = "option '$name' needs a value"; return $r }
                    $r.Flags += $name
                    $r.Values[$name] = @($r.Values[$name] | Where-Object { $null -ne $_ }) + $v
                    break
                }
                if ($boolSet -cnotcontains $name) { $r.Error = "option '$name' is not allowed through the gateway"; return $r }
                $r.Flags += $name
            }
            continue
        }
        $r.Positionals += $item
    }
    return $r
}

function Test-HasFlag {
    param($Options, [string[]]$Names)
    foreach ($n in $Names) { if ($Options.Flags -ccontains $n) { return $true } }
    return $false
}

function Test-Attribution {
    param([string]$Text, $Config)
    return Test-AnyPattern $Text $Config.Generic.attributionPatterns -IgnoreCase
}

# $null when the commit message is acceptable, otherwise the reason.
function Test-CommitMessage {
    param([string]$Message, $Rules, [bool]$Relaxed, $Config)
    if (Test-Attribution $Message $Config) { return 'the commit message has an AI attribution line' }
    $lines = @($Message.TrimEnd() -split "`r?`n")
    $subject = $lines[0]
    if (-not $subject.Trim()) { return 'the commit message is empty' }
    if ($Relaxed -or (Test-AnyPattern $subject $Config.Generic.allowedSubjects)) { return $null }
    if ($Rules.MaxSubject -gt 0 -and $subject.Length -gt $Rules.MaxSubject) {
        return "the commit subject has $($subject.Length) characters, the limit is $($Rules.MaxSubject)"
    }
    if ($Rules.CommitPattern -and $subject -cnotmatch $Rules.CommitPattern) {
        return "the commit subject '$subject' does not follow: $($Rules.CommitHint)"
    }
    foreach ($line in @($lines | Select-Object -Skip 1)) {
        if ($line.Trim() -and -not (Test-AnyPattern $line $Config.Generic.allowedBodyLines)) {
            return "commit messages have no body except a 'Related:' line (found '$line')"
        }
    }
    return $null
}

function Test-NewBranchName {
    param([string]$Name, $Rules)
    if (-not $Name -or $Name.StartsWith('-')) { return "invalid branch name '$Name'" }
    if (Test-AnyPattern $Name $Rules.Protected) { return "'$Name' is a protected branch name" }
    if ($Rules.NewBranch.Count -gt 0 -and -not (Test-AnyPattern $Name $Rules.NewBranch) -and -not (Test-AnyPattern $Name $Rules.LocalOnly)) {
        return "branch name '$Name' does not follow: $($Rules.NewBranchHint)"
    }
    return $null
}

function Test-ProtectedWork {
    param([string]$Verb, $Context, $Rules, [string]$Branch = $Context.Branch)
    if ($Context.Kind -eq 'project' -and $Branch -and (Test-AnyPattern $Branch $Rules.Protected)) {
        return "'$Verb' is not allowed on the protected branch '$Branch'; work on a task branch in a worktree"
    }
    return $null
}

function Test-ForbiddenFiles {
    param([string[]]$Files, $Rules)
    $bad = @($Files | Where-Object { $_ -and (Test-AnyPattern $_ $Rules.Forbidden -IgnoreCase) } | Select-Object -Unique)
    if ($bad.Count -gt 0) { return "these files are never committed: $($bad -join ', ')" }
    return $null
}

function Test-GitRef {
    param([string]$Dir, [string]$Ref)
    return (Get-GitFact $Dir @('rev-parse', '--verify', '--quiet', $Ref)).Code -eq 0
}

function Test-GitAdd {
    param($Rest, $Context, $Rules)
    $o = Read-GitOptions $Rest '-A --all -u --update -n --dry-run -v --verbose -N --intent-to-add --renormalize --ignore-removal --no-all'
    if ($o.Error) { return $o.Error }
    if ($Rules.Forbidden.Count -eq 0) { return $null }
    $query = @('-c', 'core.quotepath=false', 'add', '--dry-run')
    $query += @($o.Flags | Where-Object { @('-n', '--dry-run', '-v', '--verbose', '-N', '--intent-to-add') -cnotcontains $_ })
    $query += '--'
    $query += @($o.Positionals) + @($o.Paths)
    $files = @((Get-GitFact $Context.Dir $query).Lines | ForEach-Object { if ($_ -match "^add '(.*)'$") { $Matches[1] } })
    return Test-ForbiddenFiles $files $Rules
}

function Test-GitCommit {
    param($Rest, $Context, $Rules, $Config)
    $o = Read-GitOptions $Rest '-a --all --amend --no-edit -q --quiet -v --verbose --dry-run --allow-empty -o --only -i --include --status --porcelain --short' '-m --message'
    if ($o.Error) { return $o.Error }
    if (Test-HasFlag $o '--dry-run') { return $null }
    $reason = Test-ProtectedWork 'commit' $Context $Rules
    if ($reason) { return $reason }
    $amend = Test-HasFlag $o '--amend'
    if ($amend -and (Get-GitFact $Context.Dir @('branch', '-r', '--contains', 'HEAD')).Lines.Count -gt 0) {
        return '--amend would rewrite a commit that is already pushed'
    }
    $merging = (Test-GitRef $Context.Dir 'MERGE_HEAD') -or (Test-GitRef $Context.Dir 'CHERRY_PICK_HEAD') -or (Test-GitRef $Context.Dir 'REVERT_HEAD')
    $messages = @(@($o.Values['-m']) + @($o.Values['--message']) | Where-Object { $null -ne $_ })
    if ($messages.Count -gt 0) {
        $relaxed = (Test-AnyPattern $Context.Branch $Rules.LocalOnly) -or (Test-AnyPattern $Context.Branch $Rules.Relaxed)
        $reason = Test-CommitMessage ($messages -join "`n`n") $Rules $relaxed $Config
        if ($reason) { return $reason }
    }
    elseif (-not $merging -and -not ($amend -and (Test-HasFlag $o '--no-edit'))) {
        return 'pass the commit message with -m'
    }
    if ($Rules.Forbidden.Count -eq 0 -or $merging) { return $null }
    $names = @('-c', 'core.quotepath=false', 'diff', '--name-only', '--no-renames')
    $files = @((Get-GitFact $Context.Dir ($names + '--cached')).Lines)
    $paths = @($o.Positionals) + @($o.Paths)
    if ((Test-HasFlag $o '-a', '--all') -or $paths.Count -gt 0) {
        $files += (Get-GitFact $Context.Dir ($names + '--' + $paths)).Lines
    }
    return Test-ForbiddenFiles $files $Rules
}

function Test-GitPush {
    param($Rest, $Context, $Rules, $Config)
    # A worker started by Invoke-AiWorker / ask-ai runs with AI_CALL_DEPTH=1: it may commit locally but never pushes; the main AI delivers.
    if ([int]($env:AI_CALL_DEPTH) -ge 1) { return 'workers never push (AI_CALL_DEPTH >= 1); the orchestrating AI pushes after checking the diff' }
    $o = Read-GitOptions $Rest '-u --set-upstream -n --dry-run -v --verbose -q --quiet --porcelain --progress'
    if ($o.Error) { return "$($o.Error) (force, delete, mirror, tag and no-verify pushes are never allowed)" }
    if (Test-HasFlag $o '-n', '--dry-run') { return $null }
    $items = @($o.Positionals) + @($o.Paths)
    if ($items.Count -gt 0 -and $items[0] -cne 'origin') { return "push only to 'origin' (got '$($items[0])')" }
    $specs = @($items | Select-Object -Skip 1)
    if ($specs.Count -eq 0) {
        if (-not $Context.Branch) { return 'name the branch to push (HEAD is detached)' }
        $mode = (Get-GitFact $Context.Dir @('config', '--get', 'push.default')).Lines -join ''
        if ($mode -and @('simple', 'current', 'nothing') -notcontains $mode) { return "name the branch to push (push.default is '$mode')" }
        $specs = @($Context.Branch)
    }
    foreach ($spec in $specs) {
        if ($spec.StartsWith('+')) { return "force push is never allowed ('$spec')" }
        if ($spec.Contains('*')) { return "wildcard push is not allowed ('$spec')" }
        $parts = @($spec -split ':')
        if ($parts.Count -gt 2 -or -not $parts[0]) { return "deleting or rewriting a remote ref is not allowed ('$spec')" }
        $source = $parts[0]
        $target = if ($parts.Count -eq 2) { $parts[1] } else { $source }
        if ($target -ceq 'HEAD' -or $target -ceq '@') { $target = $Context.Branch }
        $target = $target -creplace '^refs/heads/', ''
        if (-not $target -or $target.StartsWith('refs/') -or (Test-GitRef $Context.Dir "refs/tags/$source")) {
            return "only branches are pushed ('$spec')"
        }
        if ($Context.Kind -eq 'workspace') {
            if ($Rules.PushBranches -cnotcontains $target) { return "the workspace repo pushes only: $($Rules.PushBranches -join ', ')" }
        }
        else {
            if (Test-AnyPattern $target $Rules.Protected) { return "'$target' is a protected branch; push a task branch and open a pull request" }
            if (Test-AnyPattern $target $Rules.LocalOnly) { return "'$target' is a local-only branch and is never pushed" }
            if (-not (Test-GitRef $Context.Dir "refs/remotes/origin/$target")) {
                $reason = Test-NewBranchName $target $Rules
                if ($reason) { return $reason }
            }
        }
        $outgoing = Get-GitFact $Context.Dir @('rev-list', '--max-count=300', $source, '--not', '--remotes=origin')
        if ($outgoing.Code -ne 0) { return "cannot resolve '$source'" }
        $relaxed = Test-AnyPattern $target $Rules.Relaxed
        foreach ($sha in $outgoing.Lines) {
            $data = (Get-GitFact $Context.Dir @('-c', 'i18n.logOutputEncoding=utf-8', 'log', '-1', '--format=%P%n%B', $sha)).Lines
            $isMerge = @(([string]$data[0]) -split ' ' | Where-Object { $_ }).Count -gt 1
            $message = @($data | Select-Object -Skip 1) -join "`n"
            $reason = Test-CommitMessage $message $Rules ($relaxed -or $isMerge) $Config
            if ($reason) { return "commit $($sha.Substring(0, 8)): $reason" }
        }
    }
    return $null
}

function Test-GitBranch {
    param($Rest, $Context, $Rules)
    $o = Read-GitOptions $Rest '-a --all -r --remotes -v --verbose -l --list --show-current --merged --no-merged --contains --no-contains --points-at -q --quiet --column --column= --no-column --no-track --track --track= -t --unset-upstream -d --delete -D -m --move -i --ignore-case --no-color --color --color=' '--format --sort --set-upstream-to -u'
    if ($o.Error) { return $o.Error }
    $names = @($o.Positionals) + @($o.Paths)
    if (Test-HasFlag $o '-d', '--delete', '-D') {
        foreach ($n in $names) {
            if (Test-AnyPattern $n $Rules.Protected) { return "the protected branch '$n' is never deleted" }
            if ((Test-HasFlag $o '-D') -and -not (Test-AnyPattern $n $Rules.LocalOnly)) { return "use 'branch -d'; -D only removes local-only temporary branches ('$n')" }
        }
        return $null
    }
    if (Test-HasFlag $o '-m', '--move') {
        if ($names.Count -eq 0) { return 'branch -m needs the new name' }
        $old = if ($names.Count -ge 2) { $names[0] } else { $Context.Branch }
        if (Test-AnyPattern $old $Rules.Protected) { return "the protected branch '$old' is never renamed" }
        return Test-NewBranchName $names[-1] $Rules
    }
    if (Test-HasFlag $o '-u', '--set-upstream-to', '--unset-upstream', '-l', '--list', '--show-current', '--merged', '--no-merged', '--contains', '--no-contains', '--points-at', '-a', '--all', '-r', '--remotes', '--format', '--sort') { return $null }
    if ($names.Count -gt 0) { return Test-NewBranchName $names[0] $Rules }
    return $null
}

function Test-GitSwitch {
    param([string]$Verb, $Rest, $Context, $Rules)
    $createOptions = if ($Verb -eq 'switch') { '-c --create' } else { '-b' }
    $detach = if ($Verb -eq 'switch') { '--detach -d' } else { '--detach' }
    $o = Read-GitOptions $Rest "-q --quiet $detach --track -t --no-track --guess --no-guess --progress" $createOptions
    if ($o.Error) { return "$($o.Error) (forced or discarding checkouts are not allowed)" }
    if ($o.Paths.Count -gt 0 -or $o.Positionals.Count -gt 1) { return "'$Verb' of files discards changes and is not allowed" }
    $created = @($o.Values.Values | ForEach-Object { $_ })
    if ($created.Count -gt 0) { return Test-NewBranchName $created[0] $Rules }
    if ($o.Positionals.Count -eq 0) { return $null }
    $target = $o.Positionals[0]
    if ($target -ceq '-') { return $null }
    if ((Test-GitRef $Context.Dir "$target^{commit}") -or (Test-GitRef $Context.Dir "refs/remotes/origin/$target")) { return $null }
    return "'$target' is not a branch or commit; restoring files discards changes and is not allowed"
}

function Test-GitWorktree {
    param($Rest, $Context, $Rules, $Config)
    $sub = [string]@($Rest)[0]
    $tail = @($Rest | Select-Object -Skip 1)
    switch -CaseSensitive ($sub) {
        'list' { return (Read-GitOptions $tail '-v --verbose --porcelain -z').Error }
        'prune' { return (Read-GitOptions $tail '-n --dry-run -v --verbose' '--expire').Error }
        'repair' { return (Read-GitOptions $tail).Error }
        'add' {
            $o = Read-GitOptions $tail '--no-track --track --detach -d -q --quiet --no-checkout --checkout --guess-remote' '-b'
            if ($o.Error) { return $o.Error }
            $pos = @($o.Positionals) + @($o.Paths)
            if ($pos.Count -lt 1 -or $pos.Count -gt 2) { return 'use: worktree add [-b <branch>] <path> [<commit-ish>]' }
            $path = ConvertTo-GatewayPath $pos[0] $Context.Dir
            if ($Context.Kind -eq 'project' -and -not $path.StartsWith("$($Config.Root)/$($Config.WorktreesDir)/", [StringComparison]::OrdinalIgnoreCase)) {
                return "worktrees of the project repos live under $($Config.WorktreesDir)/"
            }
            $new = @($o.Values['-b'] | Where-Object { $_ })
            if ($new.Count -gt 0) { return Test-NewBranchName $new[0] $Rules }
            $leaf = ($path -split '/')[-1]
            if ($pos.Count -eq 1 -and -not (Test-HasFlag $o '-d', '--detach') -and -not (Test-GitRef $Context.Dir "refs/heads/$leaf")) {
                return Test-NewBranchName $leaf $Rules
            }
            return $null
        }
        'remove' {
            $o = Read-GitOptions $tail '-f --force -q --quiet'
            if ($o.Error) { return $o.Error }
            if (-not (Test-HasFlag $o '-f', '--force')) { return $null }
            if ((@($o.Flags | Where-Object { $_ -ceq '-f' -or $_ -ceq '--force' })).Count -gt 1) { return 'double force is not allowed' }
            $pos = @($o.Positionals) + @($o.Paths)
            if ($pos.Count -ne 1) { return 'use: worktree remove --force <path>' }
            $status = Get-GitFact (ConvertTo-GatewayPath $pos[0] $Context.Dir) @('status', '--porcelain')
            if ($status.Code -ne 0) { return 'cannot read the status of that worktree' }
            $blocking = @($status.Lines | Where-Object { $_ -and -not (Test-AnyPattern $_ $Rules.Ignorable -IgnoreCase) })
            if ($blocking.Count -gt 0) { return "worktree remove --force would lose changes: $($blocking -join ' | ')" }
            return $null
        }
        default { return "'worktree $sub' is not allowed through the gateway" }
    }
}

function Test-GitReset {
    param($Rest, $Context, $Rules)
    $o = Read-GitOptions $Rest '-q --quiet --soft --mixed'
    if ($o.Error) { return "$($o.Error) (reset --hard, --merge and --keep are never allowed)" }
    if ($o.Positionals.Count -eq 0) { return $null }
    $first = $o.Positionals[0]
    if ($first -ceq 'HEAD' -or $first -ceq '@') { return $null }
    if (Test-GitRef $Context.Dir "$first^{commit}") {
        # Moving the branch: only undoing the last commit that was never pushed.
        if ($first -cmatch '^(HEAD|@)(~1?|\^1?)$' -and (Test-HasFlag $o '--soft') -and $o.Positionals.Count -eq 1 -and
            (Get-GitFact $Context.Dir @('branch', '-r', '--contains', 'HEAD')).Lines.Count -eq 0) {
            return Test-ProtectedWork 'reset' $Context $Rules
        }
        return "reset to '$first' moves the branch; only 'reset --soft HEAD~1' of an unpushed commit is allowed"
    }
    return $null
}

function Test-GitConfigCommand {
    param($Rest, $Rules)
    $list = @($Rest)
    if ($list.Count -eq 2 -and $list[0] -cmatch '^branch\.(.+)\.pushRemote$') {
        if ((Test-AnyPattern $Matches[1] $Rules.LocalOnly) -and $list[1] -ceq 'no-push-local-branch') { return $null }
        return 'git config is read-only through the gateway'
    }
    $sub = [string]$list[0]
    if ($sub -ceq 'get' -or $sub -ceq 'list') { $list = @($list | Select-Object -Skip 1) }
    $o = Read-GitOptions $list '--get --get-all --get-regexp --get-urlmatch --list -l --local --global --system --worktree --show-origin --show-scope --name-only --null -z --type= --bool --int --path --includes --all --regexp' '--default --type'
    if ($o.Error) { return 'git config is read-only through the gateway' }
    $reading = $sub -ceq 'get' -or $sub -ceq 'list' -or (Test-HasFlag $o '--get', '--get-all', '--get-regexp', '--get-urlmatch', '--list', '-l')
    if ($reading -or ($o.Positionals.Count -eq 1 -and -not $o.HasDashDash)) { return $null }
    return 'git config is read-only through the gateway'
}

function Test-GitVerb {
    param([string]$Verb, [string[]]$Rest, $Context, $Rules, $Config)
    if ($script:GitReadVerbs -ccontains $Verb) {
        foreach ($a in $Rest) {
            if ($a -ceq '--') { break }
            if ($Verb -ceq 'grep' -and $a -cmatch '^-[A-Za-z]*O') { return "'grep -O' runs a program and is not allowed" }
            if (-not $a.StartsWith('--') -or $a.Length -lt 5 -or $a -ceq '--text') { continue }
            $name = ($a -split '=')[0]
            foreach ($denied in '--output', '--open-files-in-pager', '--ext-diff', '--textconv', '--upload-pack', '--exec') {
                if ($denied.StartsWith($name, [StringComparison]::Ordinal)) { return "option '$a' is not allowed through the gateway" }
            }
        }
        return $null
    }
    switch -CaseSensitive ($Verb) {
        'add' { return Test-GitAdd $Rest $Context $Rules }
        'commit' { return Test-GitCommit $Rest $Context $Rules $Config }
        'push' { return Test-GitPush $Rest $Context $Rules $Config }
        'fetch' {
            $o = Read-GitOptions $Rest '-p --prune --all -t --tags --no-tags -q --quiet -v --verbose --dry-run --progress --no-progress --unshallow --no-recurse-submodules' '--depth'
            if ($o.Error) { return $o.Error }
            $items = @($o.Positionals) + @($o.Paths)
            if ($items.Count -gt 0 -and $items[0] -cne 'origin') { return "fetch only from 'origin'" }
            if (@($items | Select-Object -Skip 1 | Where-Object { $_ -match '[:+]' }).Count -gt 0) { return 'fetch refspecs that write local refs are not allowed' }
            return $null
        }
        'pull' {
            $o = Read-GitOptions $Rest '--ff-only --rebase --rebase= -r --autostash --no-autostash --no-rebase --no-edit --ff --no-ff -q --quiet -v --verbose --stat --no-stat'
            if ($o.Error) { return $o.Error }
            if (@($Rest | Where-Object { $_ -cmatch '^--rebase=(?!(true|false|merges)$)' }).Count -gt 0) { return 'interactive rebase is not allowed' }
            $items = @($o.Positionals) + @($o.Paths)
            if ($items.Count -gt 0 -and $items[0] -cne 'origin') { return "pull only from 'origin'" }
            if (@($items | Select-Object -Skip 1 | Where-Object { $_ -match '[:+]' }).Count -gt 0) { return 'pull refspecs are not allowed' }
            if (-not (Test-HasFlag $o '--ff-only')) { return Test-ProtectedWork 'pull without --ff-only' $Context $Rules }
            return $null
        }
        'merge' {
            $o = Read-GitOptions $Rest '--ff-only --no-ff --ff --no-edit --abort --continue --quit --stat --no-stat -q --quiet -v --verbose --no-commit --squash --log --no-log' '-m --message'
            if ($o.Error) { return $o.Error }
            if (Test-Attribution (@($o.Values.Values | ForEach-Object { $_ }) -join "`n") $Config) { return 'the merge message has an AI attribution line' }
            if (Test-HasFlag $o '--abort', '--continue', '--quit', '--ff-only') { return $null }
            return Test-ProtectedWork 'merge without --ff-only' $Context $Rules
        }
        { $_ -ceq 'cherry-pick' -or $_ -ceq 'revert' } {
            $o = Read-GitOptions $Rest '-x --abort --continue --skip --quit -n --no-commit --no-edit --allow-empty --ff' '-m --mainline'
            if ($o.Error) { return $o.Error }
            if (Test-HasFlag $o '--abort', '--quit') { return $null }
            return Test-ProtectedWork $Verb $Context $Rules
        }
        'rebase' {
            $o = Read-GitOptions $Rest '--abort --continue --skip --quit --autostash --no-autostash -q --quiet -v --verbose --stat --show-current-patch' '--onto'
            if ($o.Error) { return "$($o.Error) (interactive and exec rebases are not allowed)" }
            if (Test-HasFlag $o '--abort', '--quit', '--continue', '--skip', '--show-current-patch') { return $null }
            $branch = if ($o.Positionals.Count -ge 2) { $o.Positionals[1] } else { $Context.Branch }
            return Test-ProtectedWork 'rebase' $Context $Rules $branch
        }
        'switch' { return Test-GitSwitch $Verb $Rest $Context $Rules }
        'checkout' { return Test-GitSwitch $Verb $Rest $Context $Rules }
        'branch' { return Test-GitBranch $Rest $Context $Rules }
        'worktree' { return Test-GitWorktree $Rest $Context $Rules $Config }
        'reset' { return Test-GitReset $Rest $Context $Rules }
        'config' { return Test-GitConfigCommand $Rest $Rules }
        'restore' {
            $o = Read-GitOptions $Rest '-S --staged -q --quiet' '-s --source'
            if ($o.Error) { return $o.Error }
            if (-not (Test-HasFlag $o '-S', '--staged')) { return "only 'restore --staged' (unstage) is allowed; restoring files discards changes" }
            return $null
        }
        'stash' {
            $sub = [string]@($Rest)[0]
            if (-not $sub -or $sub.StartsWith('-')) { $sub = 'push'; $tail = @($Rest) } else { $tail = @($Rest | Select-Object -Skip 1) }
            switch -CaseSensitive ($sub) {
                'list' { return $null }
                'show' { return $null }
                'push' { return (Read-GitOptions $tail '-u --include-untracked -k --keep-index --no-keep-index -q --quiet -S --staged' '-m --message').Error }
                'pop' { return (Read-GitOptions $tail '--index -q --quiet').Error }
                'apply' { return (Read-GitOptions $tail '--index -q --quiet').Error }
                default { return "'stash $sub' is not allowed through the gateway" }
            }
        }
        'tag' {
            $items = @($Rest | ForEach-Object { $_ -creplace '^-n\d+$', '-n' })
            $o = Read-GitOptions $items '-l --list --column --no-column -n --merged --no-merged --contains --no-contains --points-at -i --ignore-case' '--sort --format'
            if ($o.Error) { return 'only listing tags is allowed through the gateway' }
            if ($o.Positionals.Count -gt 0 -and -not (Test-HasFlag $o '-l', '--list', '--merged', '--no-merged', '--contains', '--no-contains', '--points-at')) {
                return 'creating or deleting tags is not allowed through the gateway'
            }
            return $null
        }
        'remote' {
            $list = @($Rest | Where-Object { $_ -cne '-v' -and $_ -cne '--verbose' })
            if ($list.Count -eq 0 -or $list[0] -ceq 'show' -or $list[0] -ceq 'get-url') { return $null }
            return 'changing remotes is not allowed through the gateway'
        }
        'rm' { return (Read-GitOptions $Rest '-r --cached -q --quiet -n --dry-run --ignore-unmatch').Error }
        'mv' { return (Read-GitOptions $Rest '-n --dry-run -v --verbose -k').Error }
        'sparse-checkout' {
            if (@('set', 'add', 'list', 'init', 'reapply', 'disable') -ccontains [string]@($Rest)[0]) { return $null }
            return "'sparse-checkout $(@($Rest)[0])' is not allowed through the gateway"
        }
        'reflog' {
            if (@('expire', 'delete', 'drop', 'write') -ccontains [string]@($Rest)[0]) { return 'changing the reflog is not allowed' }
            return $null
        }
        'symbolic-ref' {
            $o = Read-GitOptions $Rest '--short -q --quiet --no-recurse'
            if ($o.Error -or ($o.Positionals.Count + $o.Paths.Count) -gt 1) { return 'symbolic-ref is read-only through the gateway' }
            return $null
        }
        default { return "git '$Verb' is not allowed through the gateway" }
    }
}

# Checks one git command line. Returns @{ Allowed; Reason; Verb; Repo; Write }.
function Test-GitInvocation {
    param([string[]]$GitArgs, [string]$Cwd, $Config)
    if (-not $Config) { $Config = Get-GitGatewayConfig }
    $result = @{ Allowed = $false; Reason = ''; Verb = ''; Repo = ''; Write = $false }
    $list = @($GitArgs)
    $dir = $Cwd
    $i = 0
    while ($i -lt $list.Count -and ([string]$list[$i]).StartsWith('-')) {
        $a = [string]$list[$i]
        if ($a -ceq '-C' -and $i + 1 -lt $list.Count) { $dir = ConvertTo-GatewayPath $list[$i + 1] $dir; $i += 2 }
        elseif ($a -ceq '-c' -and $i + 1 -lt $list.Count) {
            $key = ([string]$list[$i + 1] -split '=')[0]
            if (@($Config.Generic.allowedConfigOverrides) -notcontains $key) { $result.Reason = "config override '$key' is not allowed"; return $result }
            $i += 2
        }
        elseif (@('--no-pager', '--literal-pathspecs', '--no-optional-locks') -ccontains $a) { $i++ }
        elseif ($a -ceq '--version') { $result.Allowed = $true; $result.Verb = 'version'; return $result }
        else { $result.Reason = "global option '$a' is not allowed through the gateway"; return $result }
    }
    if ($i -ge $list.Count) { $result.Reason = 'no git command given'; return $result }
    $verb = [string]$list[$i]
    $rest = @($list | Select-Object -Skip ($i + 1))
    $result.Verb = $verb
    $result.Write = $script:GitReadVerbs -cnotcontains $verb
    $context = Get-GitRepoContext $dir $Config
    $result.Repo = if ($context.Kind -eq 'project') { $context.Name } else { $context.Kind }
    if ($context.Kind -eq 'none' -and $result.Write) { $result.Reason = "'$dir' is not a git repository"; return $result }
    $reason = Test-GitVerb $verb $rest $context (Get-GitRules $context $Config) $Config
    if ($reason) { $result.Reason = $reason } else { $result.Allowed = $true }
    return $result
}

function Write-GitGatewayLog {
    param([string[]]$GitArgs, [string]$Cwd, $Check)
    # Denials and changing commands are recorded; a logging failure never stops the command.
    if ($Check.Allowed -and -not $Check.Write) { return }
    try {
        $base = $env:LOCALAPPDATA
        if (-not $base) { $base = [IO.Path]::GetTempPath() }
        $folder = Join-Path $base 'ai-git-gateway'
        if (-not (Test-Path -LiteralPath $folder)) { New-Item -ItemType Directory -Path $folder -Force | Out-Null }
        $line = [ordered]@{ time = (Get-Date).ToString('s'); allowed = $Check.Allowed; repo = $Check.Repo; cwd = $Cwd
            args = @($GitArgs); reason = $Check.Reason
        } | ConvertTo-Json -Compress -Depth 3
        [IO.File]::AppendAllText((Join-Path $folder "$((Get-Date).ToString('yyyy-MM')).jsonl"), "$line`n")
    }
    catch { Write-Verbose "git gateway log failed: $($_.Exception.Message)" }
}

# For the workspace scripts: same checks as the gateway, then git. Sets $LASTEXITCODE; redirect with 2>&1 as for git.
function Invoke-GatedGit {
    param([string]$Root, [Parameter(Mandatory)][string[]]$GitArgs)
    $full = @()
    if ($Root) { $full += @('-C', $Root) }
    $full += $GitArgs
    $cwd = (Get-Location).ProviderPath
    $check = Test-GitInvocation -GitArgs $full -Cwd $cwd
    Write-GitGatewayLog -GitArgs $full -Cwd $cwd -Check $check
    if (-not $check.Allowed) { throw "[git-gateway] DENIED git $($GitArgs -join ' ') - $($check.Reason)" }
    $previous = $env:AI_GIT_GATEWAY
    $env:AI_GIT_GATEWAY = '1'
    try { & git @full }
    finally { $env:AI_GIT_GATEWAY = $previous }
}
