# Test the worker audit record without starting a real AI CLI.
# Run with: pwsh -NoProfile -File ai/tools/tests/Test-AiWorkerAudit.ps1
$ErrorActionPreference = 'Stop'
$worker = Join-Path $PSScriptRoot '..\Invoke-AiWorker.ps1'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('worker-audit-test-' + [guid]::NewGuid().ToString('N'))
$fakeDir = Join-Path $testRoot 'fake-bin'
$promptFile = Join-Path $testRoot 'prompt.txt'
$auditRoot = Join-Path $testRoot 'audits'
$worktreeParent = Join-Path $testRoot 'wt-test'
$worktree = Join-Path $worktreeParent 'worker'
$plainWorktree = Join-Path $worktreeParent 'plain'
$branch = 'tmp-worker-audit-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
$worktreeCreated = $false
$oldPath = $env:PATH
$oldAuditDir = $env:AI_SHELL_AUDIT_DIR
$oldCaller = $env:AI_CALLER
$oldDepth = $env:AI_CALL_DEPTH
$failures = 0

function Check([string]$Name, [bool]$Ok, $Detail = '') {
    if ($Ok) { Write-Host "PASS  $Name" }
    else { Write-Host "FAIL  $Name  $Detail"; $script:failures++ }
}

function Invoke-Worker([string]$WorktreePath, [string]$AuditDir, [string]$ExitCode, [switch]$DryRun) {
    $env:PATH = "$fakeDir;$oldPath"
    $env:AI_SHELL_AUDIT_DIR = $AuditDir
    $env:AI_CALLER = 'test-ai'
    Remove-Item Env:AI_CALL_DEPTH -ErrorAction SilentlyContinue
    $args = @('-NoProfile', '-File', $worker, '-Target', 'codex', '-Worktree', $WorktreePath, '-PromptFile', $promptFile, '-TimeoutSec', '60')
    if ($DryRun) { $args += '-DryRun' }
    $env:FAKE_CODEX_EXIT = $ExitCode
    $output = & pwsh @args 2>&1 | Out-String
    $exit = $LASTEXITCODE
    try { $json = $output | ConvertFrom-Json } catch { $json = $null }
    return @{ Json = $json; Exit = $exit; Output = $output }
}

function Get-AuditRecords([string]$AuditDir) {
    if (-not (Test-Path -LiteralPath $AuditDir)) { return @() }
    $files = @(Get-ChildItem -LiteralPath $AuditDir -File)
    return @($files | ForEach-Object { Get-Content -LiteralPath $_.FullName | ForEach-Object { $_ | ConvertFrom-Json } })
}

New-Item -ItemType Directory -Force -Path $fakeDir, $worktreeParent, $plainWorktree, $auditRoot | Out-Null
Set-Content -LiteralPath (Join-Path $fakeDir 'codex.cmd') -Value '@exit /b %FAKE_CODEX_EXIT%' -Encoding ASCII
$prompt = "Check marker SECRET-MARK-12345. Keep this prompt private."
Set-Content -LiteralPath $promptFile -Value $prompt -NoNewline -Encoding UTF8
. (Join-Path $PSScriptRoot '..\git\lib\GitGateway.ps1')

try {
    Invoke-GatedGit -Root $repoRoot -GitArgs 'worktree', 'add', $worktree, '-b', $branch | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not create test worktree (git exit $LASTEXITCODE)" }
    $worktreeCreated = $true

    $successDir = Join-Path $auditRoot 'success'
    $success = Invoke-Worker $worktree $successDir '0'
    $successRecords = @(Get-AuditRecords $successDir)
    $successRecord = if ($successRecords.Count -eq 1) { $successRecords[0] } else { $null }
    Check 'exit 0 reports success and writes one worker audit record' ($success.Json.ok -eq $true -and $successRecords.Count -eq 1 -and $successRecord.type -eq 'cross-ai-call' -and $successRecord.via -eq 'worker' -and $successRecord.target -eq 'codex' -and $successRecord.launched -eq $true -and $successRecord.ok -eq $true -and $null -eq $successRecord.error -and $successRecord.ai -eq 'test-ai' -and $successRecord.promptChars -eq $prompt.Length -and $successRecord.promptSha256 -match '^[0-9a-f]{64}$') $success.Output

    $failureDir = Join-Path $auditRoot 'failure'
    $failure = Invoke-Worker $worktree $failureDir '3'
    $failureRecords = @(Get-AuditRecords $failureDir)
    $failureRecord = if ($failureRecords.Count -eq 1) { $failureRecords[0] } else { $null }
    Check 'exit 3 reports failure and records the CLI exit' ($failure.Json.ok -eq $false -and $failureRecords.Count -eq 1 -and $failureRecord.ok -eq $false -and $failureRecord.error -eq 'cli-exit-nonzero' -and $failureRecord.exitCode -eq 3) $failure.Output

    $dryDir = Join-Path $auditRoot 'dry-run'
    $dry = Invoke-Worker $worktree $dryDir '0' -DryRun
    Check 'dry run writes no audit record' ($dry.Json.dryRun -eq $true -and @(Get-AuditRecords $dryDir).Count -eq 0) $dry.Output

    $plainDir = Join-Path $auditRoot 'plain-worktree'
    $plain = Invoke-Worker $plainWorktree $plainDir '0'
    Check 'plain folder is refused before launch and writes no record' ($plain.Json.ok -eq $false -and $plain.Json.error -eq 'not a git worktree' -and @(Get-AuditRecords $plainDir).Count -eq 0) $plain.Output

    $auditFiles = @(Get-ChildItem -LiteralPath $auditRoot -File -Recurse)
    $hasSecret = @($auditFiles | Where-Object { (Get-Content -LiteralPath $_.FullName -Raw) -match 'SECRET-MARK-12345' }).Count -gt 0
    Check 'prompt marker is absent from every audit file' (-not $hasSecret)
}
finally {
    if ($worktreeCreated -and (Test-Path -LiteralPath $worktree)) {
        Invoke-GatedGit -Root $repoRoot -GitArgs 'worktree', 'remove', '--force', $worktree | Out-Null
        Invoke-GatedGit -Root $repoRoot -GitArgs 'branch', '-d', $branch | Out-Null
    }
    Remove-Item Env:FAKE_CODEX_EXIT -ErrorAction SilentlyContinue
    if ($null -eq $oldPath) { Remove-Item Env:PATH -ErrorAction SilentlyContinue } else { $env:PATH = $oldPath }
    if ($null -eq $oldAuditDir) { Remove-Item Env:AI_SHELL_AUDIT_DIR -ErrorAction SilentlyContinue } else { $env:AI_SHELL_AUDIT_DIR = $oldAuditDir }
    if ($null -eq $oldCaller) { Remove-Item Env:AI_CALLER -ErrorAction SilentlyContinue } else { $env:AI_CALLER = $oldCaller }
    if ($null -eq $oldDepth) { Remove-Item Env:AI_CALL_DEPTH -ErrorAction SilentlyContinue } else { $env:AI_CALL_DEPTH = $oldDepth }
    Remove-Item -LiteralPath $testRoot -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failures -gt 0) { Write-Host "$failures check(s) FAILED"; exit 1 }
Write-Host 'All checks passed'
