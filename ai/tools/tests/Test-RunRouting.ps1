# Tests for ai/tools/lib/RunRouting.ps1 (PS 5.1 + PS 7 compatible).
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
. (Join-Path $repoRoot 'ai\tools\lib\RunRouting.ps1')

$tmpRoot = Join-Path ([IO.Path]::GetTempPath()) ('aikit-runrouting-test-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
$runsDir = Join-Path $tmpRoot 'runs'
$prevRunsDir = $env:AI_RUNS_DIR
$env:AI_RUNS_DIR = $runsDir

function Assert-Equal {
    param($Actual, $Expected, [string]$Message)
    if ($Actual -ne $Expected) {
        throw "ASSERTION FAILED: $Message (Expected: '$Expected', Actual: '$Actual')"
    }
}

try {
    New-Item -ItemType Directory -Force -Path $runsDir | Out-Null

    # 1. Create temp git repo + worktree to verify git status stays 100% clean
    $gitRepo = Join-Path $tmpRoot 'repo'
    $wtJira = Join-Path $tmpRoot 'wt-App\abc-123'
    $wtPlan = Join-Path $tmpRoot 'wt-SampleProject\plan-083-p09'
    New-Item -ItemType Directory -Force -Path $gitRepo | Out-Null
    & git -C $gitRepo init -q
    & git -C $gitRepo config user.email 'test@example.com'
    & git -C $gitRepo config user.name 'Test'
    [IO.File]::WriteAllText((Join-Path $gitRepo 'README.md'), 'init')
    & git -C $gitRepo add README.md
    & git -C $gitRepo commit -q -m 'init'
    & git -C $gitRepo worktree add -q -b 'feature/ABC-123' $wtJira
    & git -C $gitRepo worktree add -q -b 'plan/083-p09' $wtPlan

    # 2. Register both worktrees
    Register-AiWorktreeRun -RunId 'abc-123' -Worktree $wtJira -Key 'ABC-123' -Source 'jira' -Repo 'App' -Branch 'feature/ABC-123'
    Register-AiWorktreeRun -RunId 'plan-083-p09' -Worktree $wtPlan -Source 'plan' -Repo 'SampleProject' -Branch 'plan/083-p09'

    # Verify git status --short is 100% empty in both worktrees
    $stJira = @(& git -C $wtJira status --short)
    $stPlan = @(& git -C $wtPlan status --short)
    Assert-Equal $stJira.Count 0 'Jira worktree git status must be empty'
    Assert-Equal $stPlan.Count 0 'Plan worktree git status must be empty'

    # 3. Parallel sticky sessions
    $now = [DateTime]::SpecifyKind([DateTime]'2026-12-07T10:00:00', [DateTimeKind]::Utc)
    $r1 = Resolve-RunRoute -HintPath (Join-Path $wtJira 'src\File.cs') -Cwd $repoRoot -SessionId 'sess-jira' -NowUtc $now
    $r2 = Resolve-RunRoute -HintPath (Join-Path $wtPlan 'ai\tools\Foo.ps1') -Cwd $repoRoot -SessionId 'sess-plan' -NowUtc $now
    Assert-Equal $r1 'abc-123' 'Jira session should bind to abc-123'
    Assert-Equal $r2 'plan-083-p09' 'Plan session should bind to plan-083-p09'

    # Reading shared file routes each session to its own run
    $sharedFile = Join-Path $repoRoot 'ai\rules\workspace-conventions.md'
    $r1Shared = Resolve-RunRoute -HintPath $sharedFile -Cwd $repoRoot -SessionId 'sess-jira' -NowUtc $now.AddMinutes(5)
    $r2Shared = Resolve-RunRoute -HintPath $sharedFile -Cwd $repoRoot -SessionId 'sess-plan' -NowUtc $now.AddMinutes(5)
    Assert-Equal $r1Shared 'abc-123' 'Jira session reading shared file stays in abc-123'
    Assert-Equal $r2Shared 'plan-083-p09' 'Plan session reading shared file stays in plan-083-p09'

    # 4. Unassociated session goes to daily _session-yyyy-MM-dd
    $rUnk = Resolve-RunRoute -HintPath $sharedFile -Cwd $repoRoot -SessionId 'sess-unknown' -NowUtc $now
    Assert-Equal $rUnk '_session-2026-12-07' 'Unassociated session routes to daily bucket'

    # 5. Expired TTL drops back to daily _session-yyyy-MM-dd
    $expiredNow = $now.AddHours(7)
    $rExp = Resolve-RunRoute -HintPath $sharedFile -Cwd $repoRoot -SessionId 'sess-jira' -NowUtc $expiredNow
    Assert-Equal $rExp '_session-2026-12-07' 'Expired session drops back to daily bucket'

    Write-Output 'PASS: Test-RunRouting'
}
finally {
    $env:AI_RUNS_DIR = $prevRunsDir
    if (Test-Path -LiteralPath $tmpRoot) {
        Remove-Item -LiteralPath $tmpRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
