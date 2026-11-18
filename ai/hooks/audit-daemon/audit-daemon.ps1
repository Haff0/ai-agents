# Resident shell-audit daemon: keeps shell-audit-hook.ps1 loaded so each hook call skips the Windows PowerShell
# start-up and the cold JSON parse (about 0.35 s). Started on demand by AuditClient.exe; exits after 30 idle minutes.
# Protocol (named pipe AiKit-audit-<user>, current user only): request = int32 length + UTF-8 hook payload;
# reply = int32 exit code + string stdout + string stderr (BinaryWriter strings). It runs Invoke-ShellAudit unchanged.
# The hook script is re-sourced when its file changes; shell-policy.json is read on every call (as before).
param([Parameter(Mandatory)][string]$Hook)
$ErrorActionPreference = 'Stop'

$user = [Environment]::UserName
$pipe = "AiKit-audit-$user"
$created = $false
$mutex = [Threading.Mutex]::new($true, "Global\AiKit-AuditDaemon-$user", [ref]$created)
if (-not $created) { exit 0 }   # another daemon already runs

Remove-Item Env:\AI_SHELL_ROUTE -ErrorAction SilentlyContinue   # routing is handled by the client (direct path)
$logPath = Join-Path $env:LOCALAPPDATA 'AiKit\audit-daemon.log'
function Write-DaemonLog([string]$Message) {
    try {
        New-Item -ItemType Directory -Force -Path (Split-Path $logPath) | Out-Null
        if ((Test-Path -LiteralPath $logPath) -and ((Get-Item -LiteralPath $logPath).Length -gt 5MB)) {
            $oldLog = "$logPath.old"
            Move-Item -LiteralPath $logPath -Destination $oldLog -Force -ErrorAction SilentlyContinue
        }
        Add-Content -LiteralPath $logPath -Value ((Get-Date).ToString('o') + ' ' + $Message)
    }
    catch { }
}

. $Hook
$hookStamp = (Get-Item -LiteralPath $Hook).LastWriteTimeUtc
$utf8 = New-Object Text.UTF8Encoding($false)

function New-Pipe {
    $sec = New-Object IO.Pipes.PipeSecurity
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $rule = New-Object IO.Pipes.PipeAccessRule($sid, [IO.Pipes.PipeAccessRights]::FullControl, [Security.AccessControl.AccessControlType]::Allow)
    $sec.AddAccessRule($rule)
    return New-Object IO.Pipes.NamedPipeServerStream($pipe, [IO.Pipes.PipeDirection]::InOut, 8, [IO.Pipes.PipeTransmissionMode]::Byte, [IO.Pipes.PipeOptions]::Asynchronous, 4096, 4096, $sec)
}

$idleLimit = [TimeSpan]::FromMinutes(30)
$lastRequest = Get-Date
$srv = New-Pipe
$wait = $srv.BeginWaitForConnection($null, $null)
Write-DaemonLog "started pid $PID hook $Hook"

while ($true) {
    if (-not $wait.AsyncWaitHandle.WaitOne(60000)) {
        if (((Get-Date) - $lastRequest) -gt $idleLimit) { break }
        continue
    }
    $srv.EndWaitForConnection($wait)
    $conn = $srv
    $srv = New-Pipe                       # next instance is ready before this request is handled
    $wait = $srv.BeginWaitForConnection($null, $null)
    try {
        $stamp = (Get-Item -LiteralPath $Hook).LastWriteTimeUtc
        if ($stamp -ne $hookStamp) {
            . $Hook
            $hookStamp = $stamp
            Write-DaemonLog 'hook script changed, reloaded'
        }
        $br = New-Object IO.BinaryReader($conn, $utf8, $true)
        $len = $br.ReadInt32()
        if ($len -lt 0 -or $len -gt 16MB) { throw "bad request length $len" }
        $raw = $utf8.GetString($br.ReadBytes($len))
        try { $r = Invoke-ShellAudit -RawJson $raw }
        catch {
            $r = @{ ExitCode = 1; StdOut = ''; StdErr = "shell-audit-hook failed: $($_.Exception.Message)" }
        }
        $bw = New-Object IO.BinaryWriter($conn, $utf8, $true)
        $bw.Write([int]$r.ExitCode)
        $bw.Write([string]$r.StdOut)
        $bw.Write([string]$r.StdErr)
        $bw.Flush()
        $conn.WaitForPipeDrain()
    }
    catch { Write-DaemonLog "request failed: $($_.Exception.Message)" }
    finally { try { $conn.Dispose() } catch { } }
    $lastRequest = Get-Date
}

Write-DaemonLog 'idle timeout, exiting'
$srv.Dispose()
$mutex.Dispose()
