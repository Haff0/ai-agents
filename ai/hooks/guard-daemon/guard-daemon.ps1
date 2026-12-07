# Resident guard daemon: keeps ai/hooks/pre-tool-hook.ps1 (every PreToolUse guard) loaded, so a hook call skips the
# PowerShell start-up and the cold first-use cost of each guard (about 1 s per call). Started on demand by guard-client.exe
# (GuardClient.cs); one daemon per workspace root; exits after 30 idle minutes.
# Protocol (named pipe, current user only): request = BinaryWriter strings root and cwd, int32 count + (name, value) pairs
# for the AI_* variables of the caller, int32 length + UTF-8 hook payload;
# reply = int32 exit code + string stdout + string stderr. The daemon runs Invoke-PreToolHook unchanged.
# - Each guard is still loaded from its file on every request, so an edited guard or policy takes effect at once; only
#   the dispatcher file itself is re-sourced when it changes.
# - A request that fails inside the daemon is dropped without a reply: the client then runs the guards itself (fail closed).
# - Requests are handled one at a time, so the per-request environment cannot mix.
# Keep compatible with Windows PowerShell 5.1 and PowerShell 7.
param(
    [Parameter(Mandatory)][string]$Root,
    [Parameter(Mandatory)][string]$Pipe,
    [Parameter(Mandatory)][string]$MutexName
)
$ErrorActionPreference = 'Stop'

$created = $false
$mutex = New-Object Threading.Mutex($true, $MutexName, [ref]$created)
if (-not $created) { exit 0 }   # another daemon of this workspace already runs

$logPath = Join-Path $env:LOCALAPPDATA 'AiKit\guard-daemon.log'
function Write-DaemonLog([string]$Message) {
    try {
        New-Item -ItemType Directory -Force -Path (Split-Path $logPath) | Out-Null
        if ((Test-Path -LiteralPath $logPath) -and ((Get-Item -LiteralPath $logPath).Length -gt 5MB)) {
            Move-Item -LiteralPath $logPath -Destination "$logPath.old" -Force -ErrorAction SilentlyContinue
        }
        Add-Content -LiteralPath $logPath -Value ((Get-Date).ToString('o') + " [$Pipe] " + $Message)
    }
    catch { }
}

# The daemon inherits the environment of the client that started it; the AI_* variables belong to one request only.
function Clear-RequestEnvironment {
    foreach ($item in @(Get-ChildItem Env: | Where-Object { $_.Name -like 'AI_*' })) { Remove-Item -LiteralPath "Env:\$($item.Name)" }
}

function New-PipeServer {
    $maxInstances = 8
    if ($PSVersionTable.PSEdition -eq 'Core') {
        $options = [IO.Pipes.PipeOptions]([int][IO.Pipes.PipeOptions]::Asynchronous -bor [int][IO.Pipes.PipeOptions]::CurrentUserOnly)
        return New-Object IO.Pipes.NamedPipeServerStream($Pipe, [IO.Pipes.PipeDirection]::InOut, $maxInstances, [IO.Pipes.PipeTransmissionMode]::Byte, $options)
    }
    $security = New-Object IO.Pipes.PipeSecurity
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $security.AddAccessRule((New-Object IO.Pipes.PipeAccessRule($sid, [IO.Pipes.PipeAccessRights]::FullControl, [Security.AccessControl.AccessControlType]::Allow)))
    return New-Object IO.Pipes.NamedPipeServerStream($Pipe, [IO.Pipes.PipeDirection]::InOut, $maxInstances, [IO.Pipes.PipeTransmissionMode]::Byte, [IO.Pipes.PipeOptions]::Asynchronous, 4096, 4096, $security)
}

# Reads one request from the connection and returns its parts.
function Read-Request {
    param($Connection, $Encoding)
    $reader = New-Object IO.BinaryReader($Connection, $Encoding, $true)
    $null = $reader.ReadString()   # the client's root: the pipe name already ties the request to this workspace
    $request = @{ Cwd = $reader.ReadString(); Env = @{}; Payload = '' }
    $count = $reader.ReadInt32()
    if ($count -lt 0 -or $count -gt 1000) { throw "bad variable count $count" }
    for ($i = 0; $i -lt $count; $i++) { $name = $reader.ReadString(); $request.Env[$name] = $reader.ReadString() }
    $length = $reader.ReadInt32()
    if ($length -lt 0 -or $length -gt 16MB) { throw "bad request length $length" }
    $request.Payload = $Encoding.GetString($reader.ReadBytes($length))
    return $request
}

# Runs the guards for one request. Throws when the dispatcher fails, so no reply is sent.
function Invoke-Request {
    param($Request)
    Clear-RequestEnvironment
    foreach ($name in $Request.Env.Keys) { Set-Item -LiteralPath "Env:\$name" -Value $Request.Env[$name] }
    try {
        if ($Request.Cwd -and (Test-Path -LiteralPath $Request.Cwd -PathType Container)) {
            Set-Location -LiteralPath $Request.Cwd
            [Environment]::CurrentDirectory = $Request.Cwd
        }
        $result = Invoke-PreToolHook -RawJson $Request.Payload
        if ($null -eq $result -or $null -eq $result.ExitCode) { throw 'the dispatcher returned no result.' }
        return $result
    }
    finally { Clear-RequestEnvironment }
}

Clear-RequestEnvironment
$dispatcher = Join-Path $Root 'ai\hooks\pre-tool-hook.ps1'
. $dispatcher
$dispatcherStamp = (Get-Item -LiteralPath $dispatcher).LastWriteTimeUtc
$utf8 = New-Object Text.UTF8Encoding($false)
$idleLimit = [TimeSpan]::FromMinutes(30)
$lastRequest = Get-Date
$server = New-PipeServer
$wait = $server.BeginWaitForConnection($null, $null)
Write-DaemonLog "started pid $PID host $($PSVersionTable.PSVersion) root $Root"

while ($true) {
    if (-not $wait.AsyncWaitHandle.WaitOne(60000)) {
        if (((Get-Date) - $lastRequest) -gt $idleLimit -or -not (Test-Path -LiteralPath $dispatcher)) { break }
        continue
    }
    $server.EndWaitForConnection($wait)
    $connection = $server
    $server = New-PipeServer                 # the next instance is ready before this request is handled
    $wait = $server.BeginWaitForConnection($null, $null)
    try {
        $stamp = (Get-Item -LiteralPath $dispatcher).LastWriteTimeUtc
        if ($stamp -ne $dispatcherStamp) {
            . $dispatcher
            $dispatcherStamp = $stamp
            Write-DaemonLog 'dispatcher changed, reloaded'
        }
        $result = Invoke-Request (Read-Request $connection $utf8)
        $writer = New-Object IO.BinaryWriter($connection, $utf8, $true)
        $writer.Write([int]$result.ExitCode)
        $writer.Write([string]$result.StdOut)
        $writer.Write([string]$result.StdErr)
        $writer.Flush()
        $connection.WaitForPipeDrain()
    }
    catch { Write-DaemonLog "request dropped: $($_.Exception.Message)" }
    finally { try { $connection.Dispose() } catch { } }
    $lastRequest = Get-Date
}

Write-DaemonLog 'idle timeout, exiting'
$server.Dispose()
$mutex.Dispose()
