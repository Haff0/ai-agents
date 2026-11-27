# Test of ai/tools/Invoke-AiWorkerBatch.ps1. Calls no AI; every worker invocation uses -DryRun.
# Run only when asked: pwsh -NoProfile -File ai/tools/tests/Test-AiWorkerBatch.ps1
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\git\lib\GitGateway.ps1')   # Invoke-GatedGit: scripts never call git directly (ai/rules/git-gateway.md)
$script = Join-Path $PSScriptRoot '..\Invoke-AiWorkerBatch.ps1'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
$tempDir = Join-Path ([IO.Path]::GetTempPath()) ('batch-test-' + [guid]::NewGuid().ToString('N'))
$wtParent = Join-Path $tempDir 'wt-test'
$wtGroup = Join-Path $wtParent 'wt-Repo'
$jobsDir = Join-Path $tempDir 'jobs'
$gitRepo = $repoRoot
$branches = @()
$worktrees = @()
$failures = 0
New-Item -ItemType Directory -Force -Path $jobsDir, $wtGroup | Out-Null

function Check([string]$Name, [bool]$Ok, $Detail = '') {
    if ($Ok) { Write-Host "PASS  $Name" } else { Write-Host "FAIL  $Name  $Detail"; $script:failures++ }
}

function Invoke-Batch($Jobs, [switch]$Commit, [string]$FileName = 'jobs.json') {
    $path = Join-Path $jobsDir $FileName
    if ($Jobs -is [string]) { Set-Content -LiteralPath $path -Value $Jobs -Encoding utf8 }
    else { $Jobs | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $path -Encoding utf8 }
    $cmdArgs = @('-NoProfile', '-File', $script, '-JobsFile', $path, '-DryRun')
    if ($Commit) { $cmdArgs += '-Commit' }
    $lines = @(& pwsh @cmdArgs 2>&1)
    $jsonLine = $lines | Where-Object { "$($_)".TrimStart().StartsWith('{') } | Select-Object -Last 1
    $parsed = $null
    if ($jsonLine) { try { $parsed = "$jsonLine" | ConvertFrom-Json } catch { } }
    [pscustomobject]@{ Result = $parsed; Raw = ($lines -join "`n") }
}

function Job([string]$Id, [string]$Worktree, [string]$PromptFile = 'prompt.md', [string]$CommitMessage = 'test commit', [string]$Tier = 'T2') {
    @{ id = $Id; target = 'codex'; worktree = $Worktree; promptFile = $PromptFile; tier = $Tier; commitMessage = $CommitMessage }
}

try {
    $prompt = Join-Path $jobsDir 'prompt.md'
    Set-Content -LiteralPath $prompt -Value 'Test prompt.' -Encoding utf8
    for ($i = 1; $i -le 2; $i++) {
        $branch = 'tmp-batch-test-' + [guid]::NewGuid().ToString('N')
        $path = Join-Path $wtGroup ('job-' + $i)
        Invoke-GatedGit -Root $gitRepo -GitArgs 'worktree', 'add', $path, '-b', $branch 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Could not create temporary worktree $path" }
        $branches += $branch
        $worktrees += $path
    }

    $wt1 = $worktrees[0]
    $wt2 = $worktrees[1]
    $cases = @(
        (Job 'one' $wt1),
        (Job 'two' $wt2)
    )

    $r = Invoke-Batch @{ jobs = @((Job 'a' $wt1), (Job 'b' $wt2), (Job 'c' $wt1), (Job 'd' $wt2), (Job 'e' $wt1)) }
    Check 'five jobs rejected with JSON error mentioning 4' ($r.Result -and -not $r.Result.ok -and $r.Result.error -match '4') $r.Raw

    $r = Invoke-Batch @{ jobs = @((Job 'duplicate' $wt1), (Job 'duplicate' $wt2)) }
    Check 'duplicate job id rejected' ($r.Result -and -not $r.Result.ok -and $r.Result.error -match 'duplicate job id') $r.Raw

    $r = Invoke-Batch @{ jobs = @((Job 'same-a' $wt1), (Job 'same-b' $wt1)) }
    Check 'two jobs on one worktree rejected' ($r.Result -and -not $r.Result.ok -and $r.Result.error -match 'one worker per worktree') $r.Raw

    $r = Invoke-Batch @{ jobs = @((Job 'missing-prompt' $wt1 'absent.md'), (Job 'later' $wt2)) }
    Check 'missing prompt file rejected' ($r.Result -and -not $r.Result.ok -and $r.Result.error -match 'prompt file not found') $r.Raw

    $r = Invoke-Batch @{ jobs = @((Job 'no-message' $wt1 -CommitMessage ''), (Job 'later' $wt2)) } -Commit
    Check '-Commit without commitMessage rejected' ($r.Result -and -not $r.Result.ok -and $r.Result.error -match 'needs commitMessage') $r.Raw

    $r = Invoke-Batch @{ jobs = @((Job 'multiline' $wt1 -CommitMessage "first`nsecond"), (Job 'later' $wt2)) }
    Check 'multi-line commitMessage rejected' ($r.Result -and -not $r.Result.ok -and $r.Result.error -match 'commitMessage must be one line') $r.Raw

    $badTier = Job 'bad-tier' $wt1
    $badTier.tier = 'T9'
    $r = Invoke-Batch @{ jobs = @($badTier, (Job 'later' $wt2)) }
    Check 'bad tier rejected' ($r.Result -and -not $r.Result.ok -and $r.Result.error -match 'tier must be T1-T4') $r.Raw

    $oldDepth = $env:AI_CALL_DEPTH
    try {
        $env:AI_CALL_DEPTH = '1'
        $r = Invoke-Batch @{ jobs = $cases }
    }
    finally { $env:AI_CALL_DEPTH = $oldDepth }
    Check 'nested call rejected when AI_CALL_DEPTH is 1' ($r.Result -and -not $r.Result.ok -and $r.Result.error -match 'nested') $r.Raw

    $r = Invoke-Batch '{ this is not JSON' -FileName 'invalid.json'
    Check 'non-JSON jobs file rejected' ($r.Result -and -not $r.Result.ok -and $r.Result.error -match 'not valid JSON') $r.Raw

    $r = Invoke-Batch @{ jobs = @((Job 'first' $wt1), (Job 'second' $wt2)) }
    $result = $r.Result
    Check 'two-job dry run succeeds in input order with codex command' (
        $result -and $result.ok -and $result.jobs.Count -eq 2 -and
        $result.jobs[0].id -eq 'first' -and $result.jobs[1].id -eq 'second' -and
        $result.jobs[0].dryRun.command -eq 'codex' -and $result.jobs[1].dryRun.command -eq 'codex'
    ) $r.Raw
}
finally {
    $env:AI_CALL_DEPTH = $null
    for ($i = 0; $i -lt $worktrees.Count; $i++) {
        Invoke-GatedGit -Root $gitRepo -GitArgs 'worktree', 'remove', '--force', $worktrees[$i] 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) { Write-Host "FAIL  could not remove temporary worktree $($worktrees[$i])"; $failures++ }
    }
    foreach ($branch in $branches) {
        Invoke-GatedGit -Root $gitRepo -GitArgs 'branch', '-d', $branch 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) { Write-Host "FAIL  could not delete temporary branch $branch"; $failures++ }
    }
    Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
}
if ($failures -gt 0) { Write-Host "$failures check(s) FAILED"; exit 1 }
Write-Host 'All checks passed'
