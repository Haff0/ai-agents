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
    $check = Test-GitInvocation -GitArgs $gitArgs -Cwd $cwd
    Write-GitGatewayLog -GitArgs $gitArgs -Cwd $cwd -Check $check
    if (-not $check.Allowed) {
        Stop-Gateway "DENIED - $($check.Reason). Do not work around this; fix the command or ask the user to run it."
    }

    # The child inherits the console handles, so output (also binary) passes through unchanged.
    $info = [Diagnostics.ProcessStartInfo]::new('git')
    foreach ($a in $gitArgs) { $info.ArgumentList.Add($a) }
    $info.UseShellExecute = $false
    $info.WorkingDirectory = $cwd
    $info.Environment['AI_GIT_GATEWAY'] = '1'
    $info.Environment['GIT_EDITOR'] = 'true'
    $info.Environment['GIT_SEQUENCE_EDITOR'] = 'true'
    $info.Environment['GIT_PAGER'] = 'cat'
    foreach ($name in @($info.Environment.Keys | Where-Object { $_ -match '^GIT_(CONFIG|EXEC_PATH|EXTERNAL_DIFF)' })) {
        [void]$info.Environment.Remove($name)
    }
    $process = [Diagnostics.Process]::Start($info)
    $process.WaitForExit()
    exit $process.ExitCode
}
catch {
    Stop-Gateway "failed, nothing was run: $($_.Exception.Message)"
}
