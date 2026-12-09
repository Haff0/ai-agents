# Unit tests for ai/hooks/build-guard-hook.ps1.
# Run: pwsh -NoProfile -File ai/tools/tests/Test-BuildGuard.ps1
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
$project = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'ai\project.json') | ConvertFrom-Json
$repo = [string]@($project.repos)[0]
$reposDir = [string]$project.paths.reposDir
$wtDir = [string]$project.paths.worktreesDir

. (Join-Path $root 'ai\hooks\build-guard-hook.ps1')

$passed = 0
$failed = 0

function Assert-Case {
    param([string]$Name, [string]$Client, [string]$PayloadJson, [bool]$ExpectBlock)
    $r = Invoke-BuildGuard -RawJson $PayloadJson -Client $Client -Root $root
    $blocked = if ($Client -eq 'agy') { $r.StdOut -match '"decision":"deny"' }
               elseif ($Client -eq 'cursor') { $r.StdOut -match '"permission":"deny"' }
               else { $r.ExitCode -eq 2 }
    if ($blocked -eq $ExpectBlock) {
        $script:passed++
        Write-Host "PASS: $Name"
    }
    else {
        $script:failed++
        Write-Host "FAIL: $Name (expected block=$ExpectBlock, got block=$blocked, exit=$($r.ExitCode), out=$($r.StdOut), err=$($r.StdErr))"
    }
}

function Make-ClaudePayload {
    param([string]$Cmd, [string]$Cwd = $root)
    return (@{ tool_name = 'PowerShell'; tool_input = @{ command = $Cmd }; cwd = $Cwd } | ConvertTo-Json -Compress -Depth 4)
}

function Make-AgyPayload {
    param([string]$Cmd, [string]$Cwd = $root)
    return (@{ toolCall = @{ name = 'run_command'; args = @{ CommandLine = $Cmd } }; cwd = $Cwd } | ConvertTo-Json -Compress -Depth 5)
}

$wtTask = "$root\$wtDir\wt-$repo\sample-task"
$wtFast = "$root\$wtDir\wt-$repo\fast-build-sample-task"
$wtBase = "$root\$wtDir\wt-$repo\fast-build"
$wtMig  = "$root\$wtDir\wt-$repo\migration-sample-task"
$srcRepo = "$root\$reposDir\$repo"

# Should BLOCK
Assert-Case 'Block dotnet build in task worktree (Claude)' 'claude' (Make-ClaudePayload "dotnet build `"$wtTask\BoApi\BoApi\BoApi.csproj`"") $true
Assert-Case 'Block dotnet build in task worktree (agy)' 'agy' (Make-AgyPayload "dotnet build `"$wtTask\BoApi\BoApi\BoApi.csproj`"") $true
Assert-Case 'Block dotnet build via $wt variable assignment (agy)' 'agy' (Make-AgyPayload "`$wt = `"$wtTask`"; dotnet build `"`$wt\BoApi\BoApi\BoApi.csproj`"") $true
Assert-Case 'Block dotnet test in main repo checkout (Claude)' 'claude' (Make-ClaudePayload "dotnet test `"$srcRepo\BoApi\BoApi.sln`"") $true
Assert-Case 'Block cd into task worktree + bare dotnet build' 'claude' (Make-ClaudePayload "cd `"$wtTask\BoApi`"; dotnet build") $true
Assert-Case 'Block bare dotnet build when cwd is inside task worktree' 'claude' (Make-ClaudePayload 'dotnet build' "$wtTask\BoApi") $true
Assert-Case 'Block msbuild in main repo checkout' 'claude' (Make-ClaudePayload "msbuild `"$srcRepo\BoApi\BoApi\BoApi.csproj`"") $true

# Should ALLOW
Assert-Case 'Allow dotnet build in fast-build-<task> worktree (Claude)' 'claude' (Make-ClaudePayload "dotnet build -c Debug `"$wtFast\BoApi\BoApi\BoApi.csproj`"") $false
Assert-Case 'Allow dotnet build in fast-build-<task> worktree (agy)' 'agy' (Make-AgyPayload "dotnet build -c Debug `"$wtFast\BoApi\BoApi\BoApi.csproj`"") $false
Assert-Case 'Allow dotnet build in base fast-build worktree (cache refresh)' 'claude' (Make-ClaudePayload "dotnet build -c Debug `"$wtBase\BoApi\BoApi\BoApi.csproj`"") $false
Assert-Case 'Allow dotnet build in migration-<task> worktree' 'claude' (Make-ClaudePayload "dotnet build `"$wtMig\BoApi\Entities\Entities.csproj`"") $false
Assert-Case 'Allow dotnet test for external tests/ project' 'claude' (Make-ClaudePayload "dotnet test `"$root\tests\sample\Sample.Tests.csproj`"") $false
Assert-Case 'Allow Invoke-HotfixBuild.ps1 wrapper' 'agy' (Make-AgyPayload "pwsh -NoProfile -File ai-project/tools/Invoke-HotfixBuild.ps1 -Worktree `"$wtTask`" -Reason `"hotfix`"") $false
Assert-Case 'Allow Deliver-JiraTask.ps1 wrapper' 'agy' (Make-AgyPayload "pwsh -NoProfile -File ai-project/tools/Deliver-JiraTask.ps1 -Worktree `"$wtTask`" -DryRun") $false
Assert-Case 'Allow non-build command mentioning task worktree' 'agy' (Make-AgyPayload "Get-Content `"$wtTask\BoApi\BoApi\BoApi.csproj`"") $false
Assert-Case 'Allow dotnet --version' 'claude' (Make-ClaudePayload 'dotnet --version') $false

Write-Host "`nTotal: $passed passed, $failed failed."
if ($failed -gt 0) { exit 1 }
