<#
.SYNOPSIS
  End-to-end delivery wrapper for a Jira task worktree (`commit build push pr` + cleanup) in one command.
.DESCRIPTION
  Runs the workspace delivery sequence in order, strictly through the git gateway and project safety rules:
    1. Validate worktree (must be under worktree/wt-<Repo>/), branch, destination, and commit message
       (English-only L-001, no attribution L-007, git-conventions format). Optionally stages and commits
       when -CommitMessage is provided.
    2. Build & test (unless -SkipBuild or -DryRun):
       - Normal dev-based branches: prepares fast-build-<task> via Start-FastBuild.ps1 and runs
         `dotnet build` (+ optional -TestProjects `dotnet test`) with fast-build-migrations.targets.
       - hotfix/prelive/release branches: inspects real TargetFramework and divergence against
         local/fast-build; stops with exit code 2 unless -ApproveHotfixBuild is passed (after user approval),
         then builds via Invoke-HotfixBuild.ps1.
    3. Push & PR (unless -NoPush): runs scripts/new-bitbucket-pr.ps1 with -DryRun first, then for real
       (never passing -Description so only the commit's Related: line is used).
    3b. Jira transition after the PR is created: moves the Jira task (key from -Task or the branch) to
       -JiraReviewStatus (default "Code Review") with `acli`, only when its current status is one of
       -JiraFromStatuses (default "In Progress", "In Development"); otherwise, or with -NoJiraTransition, it is
       left as is. A skipped or failed transition is only a warning; the PR stays.
    4. Cleanup after push succeeds: runs Stop-FastBuild.ps1 and removes the clean task worktree
       (unless -KeepWorktrees is set), keeping the branch intact.
  Prints one JSON summary object so the caller can log results and run Finish-Task.ps1.
.EXAMPLE
  pwsh -NoProfile -File ai-project/tools/Deliver-JiraTask.ps1 -Worktree worktree/wt-Membership/ys-12381-plan-change -DryRun
.EXAMPLE
  pwsh -NoProfile -File ai-project/tools/Deliver-JiraTask.ps1 -Worktree worktree/wt-Membership/ys-12381-plan-change -CommitMessage "feature: YS-12381 (Story YS-12146) Support plan change directions"
.EXAMPLE
  pwsh -NoProfile -File ai-project/tools/Deliver-JiraTask.ps1 -Worktree worktree/wt-Ticketing/dep-348 -ApproveHotfixBuild -Destination hotfix/cadw/DEP-348
#>
param(
    [Parameter(Mandatory)][string]$Worktree,
    [string]$Task,
    [string]$CommitMessage,
    [string[]]$Related,
    [string]$Destination,
    [string[]]$TestProjects,
    [switch]$SkipBuild,
    [switch]$ForceBuild,
    [switch]$SkipBaseUpdate,
    [switch]$ForceFetch,
    [switch]$ApproveHotfixBuild,
    [string]$HotfixReason,
    [string]$ReviewFingerprint,
    [switch]$NoPush,
    [string]$JiraReviewStatus = 'Code Review',
    [string[]]$JiraFromStatuses = @('In Progress', 'In Development'),
    [switch]$NoJiraTransition,
    [switch]$KeepWorktrees,
    [switch]$DryRun,
    [string]$BuildLogFile,
    [string]$Root
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib/FastBuild.ps1')
# Get-DotnetSummary and Get-FailedTestSummary (shared build/test log summaries) live in the shared library.
. (Join-Path $PSScriptRoot '..\..\ai\tools\lib\QuietOutput.ps1')
. (Join-Path $PSScriptRoot '..\..\ai\tools\lib\LeakScan.ps1')

$stage = 'init'
$result = [ordered]@{
    ok          = $false
    dryRun      = [bool]$DryRun
    stage       = $stage
    repo        = $null
    task        = $null
    branch      = $null
    destination = $null
    worktree    = $null
    commit      = $null
    review      = $null
    build       = $null
    tests       = @()
    pr          = $null
    jira        = $null
    cleanup     = $null
    warnings    = @()
    next        = ''
}

function Write-ResultAndExit([int]$Code) {
    $result | ConvertTo-Json -Depth 6
    exit $Code
}

function Test-LineIgnorable([string]$Line, [string[]]$Patterns) {
    foreach ($p in @($Patterns)) {
        if ($p -and ($Line -match $p)) { return $true }
    }
    return $false
}

function Get-NonIgnorableStatus([string]$Path, [string[]]$IgnorablePatterns) {
    $all = @(Get-DirtyLines $Path)
    $nonIgn = @($all | Where-Object { -not (Test-LineIgnorable $_ $IgnorablePatterns) })
    return [pscustomobject]@{ All = $all; NonIgnorable = $nonIgn }
}

function Get-HotfixFacts([string]$WtPath, [string]$BranchName, [string]$ProjectRel = 'BoApi/BoApi/BoApi.csproj') {
    $projFull = Join-Path $WtPath ($ProjectRel -replace '/', '\')
    $branchTfm = 'unknown'
    if (Test-Path -LiteralPath $projFull -PathType Leaf) {
        $m = (Get-Content -LiteralPath $projFull | Select-String '<TargetFramework>(.*?)</TargetFramework>') | Select-Object -First 1
        if ($m) { $branchTfm = $m.Matches[0].Groups[1].Value.Trim() }
    }
    $fbTfm = 'unknown'
    $divergence = '(local/fast-build not present)'
    $hasFb = (Invoke-Git -Root $WtPath -GitArgs @('rev-parse', '--verify', '--quiet', 'local/fast-build') -AllowFail).Code -eq 0
    if ($hasFb) {
        $fbProj = (Invoke-Git -Root $WtPath -GitArgs @('show', "local/fast-build:$ProjectRel") -AllowFail).Lines
        $m2 = ($fbProj | Select-String '<TargetFramework>(.*?)</TargetFramework>') | Select-Object -First 1
        if ($m2) { $fbTfm = $m2.Matches[0].Groups[1].Value.Trim() }
        $div = ((Invoke-Git -Root $WtPath -GitArgs @('rev-list', '--left-right', '--count', "local/fast-build...$BranchName") -AllowFail).Lines -join '').Trim()
        if ($div) { $divergence = $div }
    }
    return [pscustomobject]@{
        branchTfm    = $branchTfm
        fastBuildTfm = $fbTfm
        divergence   = $divergence
    }
}

function Get-JiraStatus([string]$Key) {
    $out = @(& acli jira workitem view $Key --fields 'status' 2>&1 | ForEach-Object { "$_" })
    if ($LASTEXITCODE -ne 0) { throw "acli view failed: $($out -join ' | ')" }
    $line = $out | Where-Object { $_ -match '^\s*Status:\s*(.+)$' } | Select-Object -First 1
    if (-not $line) { throw "acli view returned no status: $($out -join ' | ')" }
    return ($line -replace '^\s*Status:\s*', '').Trim()
}

# Moves the Jira task to the review status after its PR exists. Never throws: the PR is already created.
function Invoke-JiraReviewTransition([string]$Key, [string]$TargetStatus, [bool]$IsDryRun) {
    if ($NoJiraTransition) { return [ordered]@{ skipped = $true; reason = '-NoJiraTransition' } }
    $Key = "$Key".ToUpperInvariant()
    if ($Key -notmatch '^[A-Z][A-Z0-9]*-\d+$') { return [ordered]@{ skipped = $true; reason = "task '$Key' is not a Jira key" } }
    if (-not (Get-Command acli -ErrorAction SilentlyContinue)) {
        $result.warnings += "Jira $Key not moved to '$TargetStatus': acli not found."
        return [ordered]@{ ok = $false; key = $Key; error = 'acli not found' }
    }
    try {
        $before = Get-JiraStatus $Key
        if ($before -eq $TargetStatus) { return [ordered]@{ ok = $true; key = $Key; action = 'already'; status = $before } }
        if (@($JiraFromStatuses | Where-Object { $_ -eq $before }).Count -eq 0) {
            $result.warnings += "Jira $Key not moved to '$TargetStatus': status '$before' is not one of: $($JiraFromStatuses -join ', ')."
            return [ordered]@{ ok = $true; key = $Key; action = 'skipped-status'; status = $before; allowedFrom = @($JiraFromStatuses) }
        }
        if ($IsDryRun) { return [ordered]@{ ok = $true; key = $Key; action = 'would-transition'; from = $before; to = $TargetStatus } }
        $out = @(& acli jira workitem transition --key $Key --status $TargetStatus --yes 2>&1 | ForEach-Object { "$_" })
        $code = $LASTEXITCODE
        $after = Get-JiraStatus $Key
        if ($code -ne 0 -or $after -ne $TargetStatus) { throw "status is '$after' (acli exit $code): $($out -join ' | ')" }
        return [ordered]@{ ok = $true; key = $Key; action = 'transitioned'; from = $before; to = $after }
    } catch {
        $result.warnings += "Jira $Key not moved to '$TargetStatus': $($_.Exception.Message)"
        return [ordered]@{ ok = $false; key = $Key; error = $_.Exception.Message }
    }
}

try {
    $Root = Resolve-WorkspaceRoot $Root
    $cfg = Get-ProjectConfig $Root
    $wtFull = if ([IO.Path]::IsPathRooted($Worktree)) { [IO.Path]::GetFullPath($Worktree) } else { [IO.Path]::GetFullPath((Join-Path $Root $Worktree)) }
    $wtNorm = ($wtFull -replace '\\', '/').TrimEnd('/')
    $wtDirNorm = (($Root -replace '\\', '/').TrimEnd('/')) + '/' + (($cfg.paths.worktreesDir -replace '\\', '/').Trim('/'))

    if (-not (Test-Path -LiteralPath $wtFull -PathType Container)) {
        throw "Worktree directory not found: $wtFull"
    }
    $repoPattern = '^' + [regex]::Escape($wtDirNorm) + '/wt-(?<repo>[^/]+)/[^/]+$'
    if ($wtNorm -notmatch $repoPattern) {
        throw "Deliver-JiraTask.ps1 only runs on a task worktree under $($cfg.paths.worktreesDir)/wt-<Repo>/<slug> (got: $wtFull)."
    }
    $Repo = $Matches.repo
    if ($cfg.repos -notcontains $Repo) { throw "Unknown repo '$Repo' (expected one of: $($cfg.repos -join ', '))." }
    $gitRoot = Get-RepoGitRoot -Cfg $cfg -Root $Root -Repo $Repo
    $repoSettings = Get-RepoSettings -Cfg $cfg -Root $Root -Repo $Repo
    $projectRel = if ($repoSettings -and $repoSettings.buildProject) { [string]$repoSettings.buildProject } else { 'BoApi/BoApi/BoApi.csproj' }
    $useFastBuild = if ($repoSettings -and $null -ne $repoSettings.fastBuild) { [bool]$repoSettings.fastBuild } else { $true }

    $branch = ((Invoke-Git -Root $wtFull -GitArgs @('branch', '--show-current')).Lines -join '').Trim()
    if (-not $branch) { throw "Detached HEAD in $wtFull; check out the task branch first." }
    if (-not $Destination) { $Destination = Get-DefaultBase -Cfg $cfg -Root $Root -Repo $Repo }
    if (-not $Task) {
        if ($branch -match '(?<k>[A-Z][A-Z0-9]*-\d+)') { $Task = $Matches.k }
        else { $Task = Split-Path -Leaf $wtFull }
    }

    $result.repo = $Repo
    $result.task = $Task
    $result.branch = $branch
    $result.destination = $Destination
    $result.worktree = $wtFull

    $gwCfg = Get-GitGatewayConfig -Root $Root
    $rules = Get-GitRules (Get-GitRepoContext $wtFull $gwCfg) $gwCfg

    # --- Stage 0: Secret scan and independent review gate (all changes since the destination branch) ---
    $stage = 'review'
    $result.stage = $stage
    $rdRaw = & pwsh -NoProfile -File (Join-Path $PSScriptRoot '..\..\ai\tools\Get-ReviewDiff.ps1') -Repo $wtFull -Base "origin/$Destination"
    $rd = ($rdRaw -join "`n") | ConvertFrom-Json
    if (-not $rd.ok) { throw "Get-ReviewDiff.ps1 failed: $($rd.error)" }
    # Commits already on the branch are scanned too: a secret removed later is still pushed.
    $range = "origin/$Destination..HEAD"
    $found = @($rd.secrets) +
        @(Find-SecretPaths @((Invoke-Git -Root $wtFull -GitArgs @('log', '--format=', '--name-only', '--diff-filter=AMR', $range)).Lines)) +
        @(Find-SecretLines @((Invoke-Git -Root $wtFull -GitArgs @('log', '--format=', '-p', '--no-color', $range)).Lines))
    $found = @($found | Where-Object { $_ } | Sort-Object -Unique)
    if ($found.Count -gt 0) { throw "Secrets found, nothing committed or pushed: $($found -join ', ')" }

    $risk = @($rd.highRisk)
    $result.review = [ordered]@{ highRisk = $risk; fingerprint = $rd.fingerprint; reviewed = ($ReviewFingerprint -eq $rd.fingerprint) }
    if ($risk.Count -gt 0 -and $ReviewFingerprint -ne $rd.fingerprint -and -not $NoPush) {
        $next = "High-risk change ($($risk -join ', ')): run agent change-reviewer against origin/$Destination, handle blocker/major findings, then re-run with -ReviewFingerprint <fingerprint of the reviewed diff> (current: $($rd.fingerprint))."
        if ($DryRun) { $result.warnings += $next }
        else {
            $result.stage = 'review-required'
            $result.next = $next
            Write-ResultAndExit 2
        }
    }

    # --- Stage 1: Commit & validate commit message (L-001, L-007, git-conventions) ---
    $stage = 'commit'
    $result.stage = $stage
    $status = Get-NonIgnorableStatus -Path $wtFull -IgnorablePatterns $rules.Ignorable
    $didCommit = $false

    if ($CommitMessage) {
        $fullMsg = $CommitMessage.Trim()
        if ($Related -and $Related.Count -gt 0 -and ($fullMsg -notmatch '(?m)^Related:')) {
            $fullMsg = "$fullMsg`n`nRelated: $($Related -join ', ')"
        }
        if ($fullMsg -match '[^\x00-\x7F]') {
            throw 'CommitMessage contains non-ASCII characters; commit text must be English only (L-001).'
        }
        $msgProblem = Test-CommitMessage $fullMsg $rules $false $gwCfg
        if ($msgProblem) { throw "CommitMessage rejected by git-gateway rules: $msgProblem" }

        if ($status.NonIgnorable.Count -gt 0) {
            if ($DryRun) {
                $result.commit = [ordered]@{ action = 'would-commit'; files = $status.NonIgnorable.Count; message = $fullMsg }
            } else {
                $porcelain = @((Invoke-Git -Root $wtFull -GitArgs @('-c', 'core.quotepath=false', 'status', '--porcelain=v1', '-uall')).Lines | Where-Object { $_ -and $_.Length -ge 4 })
                $toStageExist = [System.Collections.Generic.List[string]]::new()
                $toStageGone  = [System.Collections.Generic.List[string]]::new()
                foreach ($pl in $porcelain) {
                    if (Test-LineIgnorable $pl $rules.Ignorable) { continue }
                    $rest = $pl.Substring(3)
                    $paths = if ($rest -like '* -> *') { $rest -split ' -> ', 2 } else { @($rest) }
                    foreach ($p in $paths) {
                        $cleanP = $p.Trim('"')
                        if (Test-Path -LiteralPath (Join-Path $wtFull ($cleanP -replace '/', '\'))) {
                            $toStageExist.Add($cleanP)
                        } else {
                            $toStageGone.Add($cleanP)
                        }
                    }
                }
                if ($toStageExist.Count -gt 0) {
                    [void](Invoke-Git -Root $wtFull -GitArgs (@('add', '--') + @($toStageExist | Select-Object -Unique)))
                }
                if ($toStageGone.Count -gt 0) {
                    [void](Invoke-Git -Root $wtFull -GitArgs (@('add', '-A', '--') + @($toStageGone | Select-Object -Unique)))
                }
                [void](Invoke-Git -Root $wtFull -GitArgs @('commit', '-m', $fullMsg))
                $didCommit = $true
            }
        } else {
            $result.warnings += 'CommitMessage was passed, but worktree has no uncommitted changes; using existing HEAD.'
        }
    } elseif ($status.NonIgnorable.Count -gt 0) {
        if (-not $NoPush -and -not $DryRun) {
            throw "Task worktree has $($status.NonIgnorable.Count) uncommitted change(s). Pass -CommitMessage to commit them first, or commit manually before pushing."
        }
        $result.warnings += "Task worktree has $($status.NonIgnorable.Count) uncommitted change(s) (not committed)."
    }

    if (-not ($DryRun -and $CommitMessage -and $status.NonIgnorable.Count -gt 0)) {
        $headSha = ((Invoke-Git -Root $wtFull -GitArgs @('rev-parse', '--short', 'HEAD')).Lines -join '').Trim()
        $headMsg = ((Invoke-Git -Root $wtFull -GitArgs @('log', '-1', '--format=%B')).Lines -join "`n").Trim()
        if ($NoPush -and -not $CommitMessage -and $status.NonIgnorable.Count -gt 0) {
            $result.commit = [ordered]@{ action = 'skipped-check-no-push'; sha = $headSha; uncommitted = $status.NonIgnorable.Count }
        } else {
            if ($headMsg -match '[^\x00-\x7F]') {
                throw "HEAD commit ($headSha) contains non-ASCII characters (L-001). Fix commit message before pushing."
            }
            $headProblem = Test-CommitMessage $headMsg $rules $false $gwCfg
            if ($headProblem) { throw "HEAD commit ($headSha) fails git-gateway rules: $headProblem" }
            $result.commit = [ordered]@{
                action  = if ($didCommit) { 'committed' } else { 'verified-existing' }
                sha     = $headSha
                message = $headMsg
            }
        }
    }

    # --- Stage 2: Build & test (build-test.md, fast-build, L-008) ---
    $stage = 'build'
    $result.stage = $stage
    $isHotfixBranch = ($branch -match '^(hotfix|prelive|release)/')
    $targetsFile = Join-Path $PSScriptRoot 'fast-build-migrations.targets'

    if ($SkipBuild) {
        $result.build = [ordered]@{ skipped = $true; reason = '-SkipBuild' }
    } elseif (-not $useFastBuild) {
        if ($DryRun) {
            $result.build = [ordered]@{ mode = 'would-run-direct-build'; project = $projectRel }
        } else {
            $projFile = Join-Path $wtFull ($projectRel -replace '/', '\')
            if (-not (Test-Path -LiteralPath $projFile -PathType Leaf)) { throw "Project file not found: $projFile" }
            $logPath = if ($BuildLogFile) { $BuildLogFile } else { Join-Path $env:TEMP "deliver-$Task-build.log" }
            $logDir = Split-Path -Parent $logPath
            if ($logDir) { New-Item -ItemType Directory -Force -Path $logDir | Out-Null }
            & dotnet build -c Debug $projFile *> $logPath
            $buildExit = $LASTEXITCODE
            "exit=$buildExit" | Add-Content -LiteralPath $logPath
            $result.build = [ordered]@{
                mode     = 'direct-build'
                project  = $projectRel
                exitCode = $buildExit
                logFile  = $logPath
                summary  = @(Get-DotnetSummary $logPath)
            }
            if ($buildExit -ne 0) { throw "Build failed (exit $buildExit). See $logPath" }
        }
    } elseif ($isHotfixBranch) {
        $facts = Get-HotfixFacts -WtPath $wtFull -BranchName $branch -ProjectRel $projectRel
        if (-not $ApproveHotfixBuild) {
            $result.stage = 'hotfix-approval-required'
            $result.build = [ordered]@{
                mode         = 'hotfix-check'
                branchTfm    = $facts.branchTfm
                fastBuildTfm = $facts.fastBuildTfm
                divergence   = $facts.divergence
                approved     = $false
            }
            $result.next = "Report checked TargetFramework ($($facts.branchTfm) vs local/fast-build $($facts.fastBuildTfm)) and divergence ($($facts.divergence)) to the user, then re-run with -ApproveHotfixBuild after user approval."
            Write-ResultAndExit 2
        }
        if ($DryRun) {
            $result.build = [ordered]@{
                mode         = 'would-run-hotfix-build'
                branchTfm    = $facts.branchTfm
                fastBuildTfm = $facts.fastBuildTfm
                divergence   = $facts.divergence
            }
        } else {
            $reasonText = if ($HotfixReason) { $HotfixReason } else { "$branch is $($facts.branchTfm) vs local/fast-build $($facts.fastBuildTfm) (divergence: $($facts.divergence))" }
            $logPath = if ($BuildLogFile) { $BuildLogFile } else { Join-Path $env:TEMP "deliver-$Task-hotfix-build.log" }
            & (Join-Path $PSScriptRoot 'Invoke-HotfixBuild.ps1') -Worktree $wtFull -Project $projectRel -Reason $reasonText -LogFile $logPath -Root $Root | Out-Null
            $buildExit = $LASTEXITCODE
            $result.build = [ordered]@{
                mode         = 'hotfix-build'
                exitCode     = $buildExit
                logFile      = $logPath
                branchTfm    = $facts.branchTfm
                fastBuildTfm = $facts.fastBuildTfm
                divergence   = $facts.divergence
                summary      = @(Get-DotnetSummary $logPath)
            }
            if ($buildExit -ne 0) { throw "Hotfix build failed (exit $buildExit). See $logPath" }
        }
    } else {
        if ($DryRun) {
            $result.build = [ordered]@{ mode = 'would-run-fast-build'; task = $Task; project = $projectRel; targets = $targetsFile }
        } else {
            $fbArgs = @{ Repo = $Repo; Task = $Task; TaskBranch = $branch; TaskWorktree = $wtFull; Root = $Root }
            if ($SkipBaseUpdate) { $fbArgs.SkipBaseUpdate = $true }
            if ($ForceFetch) { $fbArgs.ForceFetch = $true }
            $fbRaw = & (Join-Path $PSScriptRoot 'Start-FastBuild.ps1') @fbArgs
            $fbExit = $LASTEXITCODE
            $fbJson = ($fbRaw -join "`n") | ConvertFrom-Json
            if ($fbExit -ne 0 -or -not $fbJson.ok) {
                throw "Start-FastBuild.ps1 failed (exit $fbExit): conflicts=$($fbJson.conflicts -join ', ')"
            }
            $fbPath = [string]$fbJson.path
            $projFile = Join-Path $fbPath ($projectRel -replace '/', '\')
            $fp = Get-FastBuildFingerprint -FastBuildPath $fbPath -Project $projectRel
            $stamp = Get-FastBuildStamp -FastBuildPath $fbPath

            if (-not $ForceBuild -and $stamp -and ($stamp.exitCode -eq 0) -and ($stamp.project -eq $projectRel) -and ($stamp.fingerprint -eq $fp)) {
                $result.build = [ordered]@{
                    mode        = 'fast-build-cached'
                    worktree    = $fbPath
                    syncedFiles = @($fbJson.syncedFiles)
                    fingerprint = $fp
                    reusedFrom  = $stamp.builtAt
                    exitCode    = 0
                    summary     = @($stamp.summary)
                }
            } else {
                $logPath = if ($BuildLogFile) { $BuildLogFile } else { Join-Path $env:TEMP "deliver-$Task-build.log" }
                $logDir = Split-Path -Parent $logPath
                if ($logDir) { New-Item -ItemType Directory -Force -Path $logDir | Out-Null }

                & dotnet build -c Debug $projFile "-p:CustomAfterMicrosoftCommonTargets=$targetsFile" *> $logPath
                $buildExit = $LASTEXITCODE
                "exit=$buildExit" | Add-Content -LiteralPath $logPath
                $summary = @(Get-DotnetSummary $logPath)
                if ($buildExit -eq 0) {
                    Save-FastBuildStamp -FastBuildPath $fbPath -Fingerprint $fp -Project $projectRel -ExitCode 0 -Summary $summary
                }
                $result.build = [ordered]@{
                    mode        = 'fast-build'
                    worktree    = $fbPath
                    syncedFiles = @($fbJson.syncedFiles)
                    fingerprint = $fp
                    exitCode    = $buildExit
                    logFile     = $logPath
                    summary     = $summary
                }
                if ($buildExit -ne 0) { throw "Fast-build failed (exit $buildExit). See $logPath" }
            }
        }
    }

    # --- Optional sequential dotnet test ---
    if ($TestProjects -and $TestProjects.Count -gt 0) {
        $stage = 'test'
        $result.stage = $stage
        foreach ($tp in $TestProjects) {
            if (-not $tp) { continue }
            $tpFull = if ([IO.Path]::IsPathRooted($tp)) { $tp } else { Join-Path $Root $tp }
            if (-not (Test-Path -LiteralPath $tpFull)) { throw "Test project not found: $tpFull" }
            if ($DryRun) {
                $result.tests += [ordered]@{ project = $tpFull; action = 'would-run' }
                continue
            }
            $tName = [IO.Path]::GetFileNameWithoutExtension($tpFull)
            $tLog = Join-Path $env:TEMP "deliver-$Task-test-$tName.log"
            & dotnet test $tpFull "-p:CustomAfterMicrosoftCommonTargets=$targetsFile" *> $tLog
            $tExit = $LASTEXITCODE
            "exit=$tExit" | Add-Content -LiteralPath $tLog
            $result.tests += [ordered]@{
                project  = $tpFull
                exitCode = $tExit
                logFile  = $tLog
                summary  = @(Get-DotnetSummary $tLog)
            }
            if ($tExit -ne 0) { throw "Test project '$tName' failed (exit $tExit). See $tLog" }
        }
    }

    # --- Stage 3: Push & PR (scripts/new-bitbucket-pr.ps1, L-006) ---
    if ($NoPush) {
        $result.pr = [ordered]@{ skipped = $true; reason = '-NoPush' }
        $result.ok = $true
        $result.stage = 'done'
        $result.next = 'Build/test completed locally (-NoPush). Re-run without -NoPush when authorized to push and open PR.'
        Write-ResultAndExit 0
    }

    $stage = 'pr-dryrun'
    $result.stage = $stage
    $prScript = Join-Path $Root 'scripts\new-bitbucket-pr.ps1'
    if (-not (Test-Path -LiteralPath $prScript)) { throw "PR script not found: $prScript" }

    $prDryArgs = @{ RepoPath = $wtFull; Destination = $Destination; DryRun = $true }
    if ($DryRun -and $CommitMessage -and $status.NonIgnorable.Count -gt 0) {
        $msgLines = ($fullMsg -split "\r?\n")
        $prDryArgs.Title = $msgLines[0].Trim()
        $prDryArgs.Description = if ($msgLines.Count -gt 1) { (($msgLines[1..($msgLines.Count - 1)] -join "`n").Trim()) } else { '' }
    }
    $dryOut = & $prScript @prDryArgs *>&1
    $dryLines = @($dryOut | ForEach-Object { "$_" })
    if ($LASTEXITCODE -ne 0) { throw "new-bitbucket-pr.ps1 -DryRun failed: $($dryLines -join ' | ')" }

    if ($DryRun) {
        $result.pr = [ordered]@{ dryRun = $true; output = $dryLines }
        $result.jira = Invoke-JiraReviewTransition -Key $Task -TargetStatus $JiraReviewStatus -IsDryRun $true
        $result.ok = $true
        $result.stage = 'dry-run-ok'
        $result.next = 'Dry run succeeded. Re-run without -DryRun to commit (if needed), build, push, create PR, and clean up worktrees.'
        Write-ResultAndExit 0
    }

    $stage = 'push-and-pr'
    $result.stage = $stage
    $prOut = & $prScript -RepoPath $wtFull -Destination $Destination *>&1
    $prLines = @($prOut | ForEach-Object { "$_" })
    if ($LASTEXITCODE -ne 0) { throw "new-bitbucket-pr.ps1 failed: $($prLines -join ' | ')" }
    $prUrl = ''
    foreach ($pl in $prLines) {
        if ($pl -match '(https://bitbucket\.org/[^\s]+/pull-requests/\d+)') { $prUrl = $Matches[1]; break }
    }
    $result.pr = [ordered]@{ url = $prUrl; destination = $Destination; output = $prLines }

    # --- Stage 3b: Move the Jira task to review now that the PR exists ---
    $stage = 'jira-transition'
    $result.stage = $stage
    $result.jira = Invoke-JiraReviewTransition -Key $Task -TargetStatus $JiraReviewStatus -IsDryRun $false

    # --- Stage 4: Cleanup after push succeeds ---
    $stage = 'cleanup'
    $result.stage = $stage
    $cleanupInfo = [ordered]@{ fastBuild = $null; taskWorktree = $null }

    if ($useFastBuild) {
        try {
            $stopRaw = & (Join-Path $PSScriptRoot 'Stop-FastBuild.ps1') -Repo $Repo -Task $Task -TaskBranch $branch -Root $Root
            $cleanupInfo.fastBuild = ($stopRaw -join "`n") | ConvertFrom-Json
        } catch {
            $cleanupInfo.fastBuild = [ordered]@{ ok = $false; error = $_.Exception.Message }
            $result.warnings += "Stop-FastBuild.ps1 reported an issue: $($_.Exception.Message)"
        }
    } else {
        $cleanupInfo.fastBuild = [ordered]@{ skipped = $true; reason = 'fastBuild=false' }
    }

    if ($KeepWorktrees) {
        $cleanupInfo.taskWorktree = [ordered]@{ removed = $false; reason = '-KeepWorktrees' }
    } else {
        $stAfter = Get-NonIgnorableStatus -Path $wtFull -IgnorablePatterns $rules.Ignorable
        if ($stAfter.NonIgnorable.Count -gt 0) {
            $cleanupInfo.taskWorktree = [ordered]@{ removed = $false; reason = "uncommitted files remain: $($stAfter.NonIgnorable -join '; ')" }
            $result.warnings += "Task worktree kept because uncommitted files remain: $($stAfter.NonIgnorable -join '; ')"
        } else {
            $rmArgs = if ($stAfter.All.Count -gt 0) { @('worktree', 'remove', '--force', $wtFull) } else { @('worktree', 'remove', $wtFull) }
            $rm = Invoke-Git -Root $gitRoot -GitArgs $rmArgs -AllowFail
            if ($rm.Code -eq 0) {
                $cleanupInfo.taskWorktree = [ordered]@{ removed = $true; forcedIgnorableOnly = ($stAfter.All.Count -gt 0) }
            } else {
                $cleanupInfo.taskWorktree = [ordered]@{ removed = $false; error = ($rm.Lines -join ' | ') }
                $result.warnings += "Could not remove task worktree: $($rm.Lines -join ' | ')"
            }
        }
    }

    $result.cleanup = $cleanupInfo
    $result.ok = $true
    $result.stage = 'done'
    $result.next = "Record PR ($prUrl), build/test evidence and cleanup in the task log, then run ai/tools/Finish-Task.ps1."
    Write-ResultAndExit 0
} catch {
    $result.ok = $false
    $result.stage = $stage
    $result.error = $_.Exception.Message
    Write-ResultAndExit 1
}
