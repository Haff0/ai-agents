# The single door to git for every AI (ai/rules/git-gateway.md). It validates the command line, records it and runs git.
#
#   pwsh -NoProfile -File <workspace>/ai/tools/git/Invoke-Git.ps1 [-C <dir>] <git command> [arguments]
#
# Exit code: the one of git; 3 when the gateway refuses the command.
# No param() block on purpose: the arguments are read from the process command line, so "--", "-n:5" or
# "--format=%h,%s" arrive exactly as written. That is why it must be started with "pwsh -File".

$ErrorActionPreference = 'Stop'

function Stop-Gateway {
    param([string]$Message)
    [Console]::Error.WriteLine("[git-gateway] $Message")
    exit 3
}

function ConvertTo-ProcessArgument {
    param([string]$Value)
    if ($Value -notmatch '[\s"]') { return $Value }
    $escaped = $Value -replace '(\\*)"', '$1$1\"'
    $escaped = $escaped -replace '(\\+)$', '$1$1'
    return '"' + $escaped + '"'
}

function Set-ProcessEnvironment {
    param($Info, [string]$Name, [string]$Value)
    if ($PSVersionTable.PSVersion.Major -ge 7) { $Info.Environment[$Name] = $Value }
    else { $Info.EnvironmentVariables[$Name] = $Value }
}

try {
    $argv = [Environment]::GetCommandLineArgs()
    $start = -1
    for ($i = 1; $i -lt $argv.Count; $i++) {
        if ($argv[$i] -notmatch '\.ps1$') { continue }
        if ([IO.Path]::GetFullPath($argv[$i], [Environment]::CurrentDirectory) -ieq $PSCommandPath) { $start = $i + 1; break }
    }
    if ($start -lt 0) { Stop-Gateway "start it as its own process: pwsh -NoProfile -File $PSCommandPath -C <dir> <git command> ..." }
    $gitArgs = @($argv | Select-Object -Skip $start)

    . (Join-Path $PSScriptRoot 'lib/GitGateway.ps1')
    $cwd = (Get-Location).ProviderPath
    $repoHint = $cwd
    for ($k = 0; $k -lt ($gitArgs.Count - 1); $k++) {
        if ($gitArgs[$k] -ceq '-C') { $repoHint = [string]$gitArgs[$k + 1]; break }
    }
    $check = Test-GitInvocation -GitArgs $gitArgs -Cwd $cwd
    Write-GitGatewayLog -GitArgs $gitArgs -Cwd $cwd -Check $check
    if (-not $check.Allowed) {
        try { . (Join-Path $PSScriptRoot '..\lib\AiActivityHelper.ps1'); Write-GatewayActivity -Category 'shell' -Tool 'Invoke-Git' -Target "git $($gitArgs -join ' ')" -Detail $check.Reason -Verdict 'blocked' -Status 'blocked' -ExitCode 3 -Cwd $cwd -HintPath $repoHint } catch { }
        Stop-Gateway "DENIED - $($check.Reason). Do not work around this; fix the command or ask the user to run it."
    }

    # The child inherits the console handles, so output (also binary) passes through unchanged.
    $info = [Diagnostics.ProcessStartInfo]::new('git')
    if ($PSVersionTable.PSVersion.Major -ge 7) { foreach ($a in $gitArgs) { $info.ArgumentList.Add($a) } }
    else { $info.Arguments = (($gitArgs | ForEach-Object { ConvertTo-ProcessArgument ([string]$_) }) -join ' ') }
    $info.UseShellExecute = $false
    $info.WorkingDirectory = $cwd
    Set-ProcessEnvironment $info 'AI_GIT_GATEWAY' '1'
    Set-ProcessEnvironment $info 'GIT_EDITOR' 'true'
    Set-ProcessEnvironment $info 'GIT_SEQUENCE_EDITOR' 'true'
    Set-ProcessEnvironment $info 'GIT_PAGER' 'cat'
    $environment = if ($PSVersionTable.PSVersion.Major -ge 7) { $info.Environment } else { $info.EnvironmentVariables }
    foreach ($name in @($environment.Keys | Where-Object { $_ -match '^GIT_(CONFIG|EXEC_PATH|EXTERNAL_DIFF)' })) {
        [void]$environment.Remove($name)
    }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $process = [Diagnostics.Process]::Start($info)
    $process.WaitForExit()
    $sw.Stop()
    if (-not ($env:AI_GIT_INTERNAL -eq '1' -and $gitArgs -contains 'rev-parse')) {
        try { . (Join-Path $PSScriptRoot '..\lib\AiActivityHelper.ps1'); Write-GatewayActivity -Category 'shell' -Tool 'Invoke-Git' -Target "git $($gitArgs -join ' ')" -DurationMs ([int]$sw.ElapsedMilliseconds) -ExitCode $process.ExitCode -Status $(if ($process.ExitCode -eq 0) { 'ok' } else { 'error' }) -Cwd $cwd -HintPath $repoHint } catch { }
    }
    exit $process.ExitCode
}
catch {
    Stop-Gateway "failed, nothing was run: $($_.Exception.Message)"
}
