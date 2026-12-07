# Automated test of ai/tools/lib/RunState.ps1 (per-run lock, schemaVersion, agentRole/model) and of
# Resolve-ActivityRunId in ai/hooks/tool-activity-hook.ps1 (active run only inside its own worktree).
# Uses a temporary AI_RUNS_DIR; never touches the real runs folder.
# Run with: pwsh -NoProfile -File ai/tools/tests/Test-RunState.ps1
#       or: powershell -NoProfile -ExecutionPolicy Bypass -File ai/tools/tests/Test-RunState.ps1
# Compatible with Windows PowerShell 5.1 and PowerShell 7+.
$ErrorActionPreference = 'Stop'

$lib = (Resolve-Path (Join-Path $PSScriptRoot '..\lib\RunState.ps1')).Path
$activityHook = (Resolve-Path (Join-Path $PSScriptRoot '..\..\hooks\tool-activity-hook.ps1')).Path
$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('run-state-test-' + [guid]::NewGuid().ToString('N'))
$runsDir = Join-Path $tempRoot 'runs'
New-Item -ItemType Directory -Force -Path $runsDir | Out-Null

$oldRuns = $env:AI_RUNS_DIR
$oldRunId = $env:AI_TASK_RUN_ID
$oldIngestUrl = $env:AI_RUNS_INGEST_URL
$env:AI_RUNS_DIR = $runsDir
Remove-Item Env:\AI_TASK_RUN_ID -ErrorAction SilentlyContinue
Remove-Item Env:\AI_RUNS_INGEST_URL -ErrorAction SilentlyContinue
$failures = 0

function Check([string]$Name, [bool]$Ok, $Detail = '') {
    if ($Ok) { Write-Host "PASS  $Name" }
    else { Write-Host "FAIL  $Name  $Detail"; $script:failures++ }
}

# Runs $Count copies of $Script on separate runspaces (threads) released at the same moment, so the writers really collide.
# $Script receives ($index, $extra) after dot-sourcing the library. Returns the error strings (empty when all succeeded).
function Invoke-ParallelWriters {
    param([int]$Count, [scriptblock]$Script, $Extra)
    $ready = New-Object System.Threading.CountdownEvent($Count)
    $gate = New-Object System.Threading.ManualResetEvent($false)
    $pool = [runspacefactory]::CreateRunspacePool(1, $Count)
    $pool.Open()
    $wrapper = {
        param($libPath, $readySignal, $startGate, $index, $extra, $body)
        . $libPath
        $readySignal.Signal() | Out-Null
        $startGate.WaitOne() | Out-Null
        & ([scriptblock]::Create($body)) $index $extra
    }
    $workers = @()
    try {
        for ($i = 0; $i -lt $Count; $i++) {
            $ps = [powershell]::Create()
            $ps.RunspacePool = $pool
            [void]$ps.AddScript($wrapper.ToString()).AddArgument($lib).AddArgument($ready).AddArgument($gate).AddArgument($i).AddArgument($Extra).AddArgument($Script.ToString())
            $workers += [pscustomobject]@{ Ps = $ps; Handle = $ps.BeginInvoke() }
        }
        [void]$ready.Wait(60000)
        [void]$gate.Set()
        $errors = @()
        foreach ($w in $workers) {
            try { [void]$w.Ps.EndInvoke($w.Handle) } catch { $errors += $_.Exception.Message }
            foreach ($e in $w.Ps.Streams.Error) { $errors += [string]$e }
        }
        return , $errors
    }
    finally {
        foreach ($w in $workers) { $w.Ps.Dispose() }
        $pool.Close()
        $pool.Dispose()
    }
}

function Read-Jsonl([string]$Path) {
    $out = @()
    foreach ($line in [IO.File]::ReadAllLines($Path)) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $out += , ($line | ConvertFrom-Json)
    }
    return $out
}

try {
    . $lib

    # a) 20 parallel writers of tool activity on the same run.
    $runA = 'run-a'
    $errs = Invoke-ParallelWriters -Count 20 -Extra $runA -Script {
        param($i, $runId)
        Add-AiToolActivity -RunId $runId -Ai 'claude' -Category 'read' -Tool 'Read' -Target "file-$i.txt" -Detail "n=$i" -SessionId "s$i"
    }
    Check 'a) 20 parallel Add-AiToolActivity calls finish without errors' (@($errs).Count -eq 0) (@($errs) -join '; ')
    Check 'a) Add-AiToolActivity does not create state.json' (-not (Test-Path -LiteralPath (Join-Path $runsDir "$runA\state.json")))
    $linesA = @(Read-Jsonl (Join-Path $runsDir "$runA\activity.jsonl"))
    Check 'a) activity.jsonl has 20 valid JSON lines' ($linesA.Count -eq 20) "lines=$($linesA.Count)"
    $badA = @($linesA | Where-Object { -not ($_.ts -and $_.ai -and $_.category -and $_.tool -and $_.target) })
    Check 'a) every line has ts, ai, category, tool, target' ($badA.Count -eq 0) "bad=$($badA.Count)"
    $targetsA = @($linesA | ForEach-Object { $_.target } | Sort-Object -Unique)
    Check 'a) all 20 distinct targets were written' ($targetsA.Count -eq 20) "distinct=$($targetsA.Count)"

    # b) 10 parallel Update-AiRunState calls, each setting its own key.
    $runB = 'run-b'
    $errs = Invoke-ParallelWriters -Count 10 -Extra $runB -Script {
        param($i, $runId)
        Update-AiRunState -RunId $runId -Patch @{ ("key$i") = "value$i" } | Out-Null
    }
    Check 'b) 10 parallel Update-AiRunState calls finish without errors' (@($errs).Count -eq 0) (@($errs) -join '; ')
    $stateB = Get-Content -Raw -LiteralPath (Join-Path $runsDir "$runB\state.json") | ConvertFrom-Json
    $missing = @(0..9 | Where-Object { $stateB.PSObject.Properties["key$_"] -eq $null -or $stateB."key$_" -ne "value$_" })
    Check 'b) all 10 keys present in state.json' ($missing.Count -eq 0) ("missing=" + ($missing -join ','))

    # c) schemaVersion, agentRole and model.
    $runC = 'run-c'
    Add-AiToolActivity -RunId $runC -Ai 'codex' -Category 'shell' -Tool 'command_execution' -Target 'ls' -AgentRole 'executor' -Model 'gpt-test'
    Add-AiToolActivity -RunId $runC -Ai 'claude' -Category 'read' -Tool 'Read' -Target 'x.txt'
    Update-AiRunState -RunId $runC -Patch @{ step = 'plan' } | Out-Null
    $stateC = Get-Content -Raw -LiteralPath (Join-Path $runsDir "$runC\state.json") | ConvertFrom-Json
    Check 'c) new state.json has schemaVersion 1' ($stateC.schemaVersion -eq 1) "schemaVersion=$($stateC.schemaVersion)"
    $linesC = @(Read-Jsonl (Join-Path $runsDir "$runC\activity.jsonl"))
    Check 'c) -AgentRole and -Model appear in the activity line' ($linesC[0].agentRole -eq 'executor' -and $linesC[0].model -eq 'gpt-test') (($linesC[0] | ConvertTo-Json -Compress))
    Check 'c) agentRole and model are null when not given' (
        $linesC[1].PSObject.Properties['agentRole'] -and $linesC[1].PSObject.Properties['model'] -and $null -eq $linesC[1].agentRole -and $null -eq $linesC[1].model
    ) (($linesC[1] | ConvertTo-Json -Compress))

    $legacyDir = Join-Path $runsDir 'run-legacy'
    New-Item -ItemType Directory -Force -Path $legacyDir | Out-Null
    [IO.File]::WriteAllText((Join-Path $legacyDir 'state.json'), '{"runId":"run-legacy","status":"running","updatedAt":"2026-01-01T00:00:00Z"}')
    Update-AiRunState -RunId 'run-legacy' -Patch @{ step = 'plan' } | Out-Null
    $stateL = Get-Content -Raw -LiteralPath (Join-Path $legacyDir 'state.json') | ConvertFrom-Json
    Check 'c) patching a snapshot without schemaVersion adds schemaVersion 1' ($stateL.schemaVersion -eq 1 -and $stateL.step -eq 'plan') "schemaVersion=$($stateL.schemaVersion)"

    Add-AiRunEvent -RunId $runC -Phase 'execute' -Status 'ok' -Message 'done' -Agent 'codex' -Model 'gpt-test' -AgentRole 'executor'
    Add-AiRunEvent -RunId $runC -Phase 'verify' -Status 'ok' -Message 'done'
    $events = @(Read-Jsonl (Join-Path $runsDir "$runC\events.jsonl"))
    Check 'c) Add-AiRunEvent -AgentRole is written as agentRole (null when omitted)' (
        $events.Count -eq 2 -and $events[0].agentRole -eq 'executor' -and $null -eq $events[1].agentRole -and $events[1].PSObject.Properties['agentRole']
    ) (($events | ConvertTo-Json -Compress))

    # e) separate processes (what the real hook does: one process per tool call).
    $runE = 'run-e'
    $jobs = @()
    for ($i = 0; $i -lt 6; $i++) {
        $jobs += Start-Job -ArgumentList $lib, $runsDir, $runE, $i -ScriptBlock {
            param($libPath, $runs, $runId, $n)
            $env:AI_RUNS_DIR = $runs
            . $libPath
            Add-AiToolActivity -RunId $runId -Ai 'claude' -Category 'read' -Tool 'Read' -Target "proc-$n.txt"
        }
    }
    [void](Wait-Job -Job $jobs -Timeout 120)
    $jobErrors = @($jobs | Where-Object { $_.State -ne 'Completed' })
    $jobs | Remove-Job -Force -ErrorAction SilentlyContinue
    $linesE = @(Read-Jsonl (Join-Path $runsDir "$runE\activity.jsonl"))
    Check 'e) 6 writers in separate processes: 6 lines without state.json' ($jobErrors.Count -eq 0 -and $linesE.Count -eq 6 -and -not (Test-Path -LiteralPath (Join-Path $runsDir "$runE\state.json"))) "jobsNotCompleted=$($jobErrors.Count) lines=$($linesE.Count)"

    # f) fail open: a lock held by someone else must not block or lose the write beyond the 2 s wait.
    $runF = 'run-f'
    $holderReady = New-Object System.Threading.ManualResetEvent($false)
    $holderPs = [powershell]::Create()
    [void]$holderPs.AddScript({
            param($libPath, $signal, $id)
            . $libPath
            $lock = Enter-AiRunLock -RunId $id
            $signal.Set() | Out-Null
            Start-Sleep -Milliseconds 4500
            Exit-AiRunLock $lock
        }).AddArgument($lib).AddArgument($holderReady).AddArgument($runF)
    $holderHandle = $holderPs.BeginInvoke()
    try {
        [void]$holderReady.WaitOne(30000)
        $sw = [Diagnostics.Stopwatch]::StartNew()
        Update-AiRunState -RunId $runF -Patch @{ step = 'blocked-lock' } | Out-Null
        $sw.Stop()
        $stateF = Get-Content -Raw -LiteralPath (Join-Path $runsDir "$runF\state.json") | ConvertFrom-Json
        Check 'f) Update-AiRunState still writes when the lock is held elsewhere' ($stateF.step -eq 'blocked-lock') "step=$($stateF.step)"
        Check 'f) the wait for a held lock stays near 2 s' ($sw.ElapsedMilliseconds -ge 1500 -and $sw.ElapsedMilliseconds -lt 4000) "elapsedMs=$($sw.ElapsedMilliseconds)"
    }
    finally {
        try { [void]$holderPs.EndInvoke($holderHandle) } catch { }
        $holderPs.Dispose()
    }

    # g) extended activity fields, length clamping, and HTTP ingest fail-open fallback.
    $runG = 'run-g'
    $longTarget = 't' * 250
    $longDetail = 'd' * 200
    $longCallId = 'c' * 150
    Add-AiToolActivity -RunId $runG -Ai 'claude' -Category 'shell' -Tool 'Bash' -Target $longTarget -Detail $longDetail `
        -CallId $longCallId -Phase 'end' -Verdict 'allowed' -Status 'ok' -DurationMs 42 -ExitCode 0 -Source 'hook'
    $linesG = @(Read-Jsonl (Join-Path $runsDir "$runG\activity.jsonl"))
    $recG = $linesG[0]
    Check 'g) extended fields written accurately' (
        $recG.phase -eq 'end' -and $recG.verdict -eq 'allowed' -and $recG.status -eq 'ok' -and
        $recG.durationMs -eq 42 -and $recG.exitCode -eq 0 -and $recG.source -eq 'hook'
    ) (($recG | ConvertTo-Json -Compress))
    Check 'g) target, detail, and callId clamped to schema max lengths' (
        $recG.target.Length -eq 200 -and $recG.detail.Length -eq 160 -and $recG.callId.Length -eq 120
    ) "t=$($recG.target.Length) d=$($recG.detail.Length) c=$($recG.callId.Length)"

    $listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, 0)
    $listener.Start()
    $closedPort = $listener.LocalEndpoint.Port
    $listener.Stop()
    $env:AI_RUNS_INGEST_URL = "http://127.0.0.1:$closedPort/api/ingest/activity"
    try {
        Add-AiToolActivity -RunId $runG -Ai 'claude' -Category 'read' -Tool 'Read' -Target 'fallback.txt' -Source 'hook'
    }
    finally {
        Remove-Item Env:\AI_RUNS_INGEST_URL -ErrorAction SilentlyContinue
    }
    $linesG2 = @(Read-Jsonl (Join-Path $runsDir "$runG\activity.jsonl"))
    Check 'g) closed ingest port falls back to local activity.jsonl' ($linesG2.Count -eq 2 -and $linesG2[1].target -eq 'fallback.txt') "lines=$($linesG2.Count)"

    # d) Resolve-ActivityRunId: the active run owns only calls inside its own worktree.
    . $activityHook
    $wt = Join-Path $tempRoot 'work\my-task'
    Set-ActiveAiRun -RunId 'run-active' -Key 'PLAN-1' -Repo 'demo' -Worktree $wt
    $inside = Join-Path $wt 'src\file.cs'
    $outside = Join-Path $tempRoot 'work\other-session'
    $sibling = $wt + '-extra\src'
    Check 'd) cwd inside the active run worktree -> that run' ((Resolve-ActivityRunId -HintPath '' -Cwd $inside) -eq 'run-active') (Resolve-ActivityRunId -HintPath '' -Cwd $inside)
    Check 'd) cwd equal to the worktree -> that run' ((Resolve-ActivityRunId -HintPath '' -Cwd $wt) -eq 'run-active')
    Check 'd) forward slashes and different case still match' ((Resolve-ActivityRunId -HintPath '' -Cwd (($wt -replace '\\', '/').ToUpperInvariant() + '/SRC')) -eq 'run-active')
    Check 'd) hint path inside the worktree (cwd elsewhere) -> that run' ((Resolve-ActivityRunId -HintPath $inside -Cwd $outside) -eq 'run-active')
    Check 'd) cwd outside the worktree -> _session' ((Resolve-ActivityRunId -HintPath '' -Cwd $outside) -eq '_session') (Resolve-ActivityRunId -HintPath '' -Cwd $outside)
    Check 'd) sibling folder sharing the worktree name prefix -> _session' ((Resolve-ActivityRunId -HintPath '' -Cwd $sibling) -eq '_session')
    Check 'd) empty cwd and hint -> _session' ((Resolve-ActivityRunId -HintPath '' -Cwd '') -eq '_session')

    Set-ActiveAiRun -RunId 'run-nowt' -Key 'PLAN-2' -Repo 'demo'
    Check 'd) active run without worktree -> _session' ((Resolve-ActivityRunId -HintPath '' -Cwd $inside) -eq '_session') (Resolve-ActivityRunId -HintPath '' -Cwd $inside)

    Set-ActiveAiRun -RunId 'run-active' -Key 'PLAN-1' -Repo 'demo' -Worktree $wt
    $jiraPath = Join-Path $tempRoot 'worktree\wt-Demo\abc-456-fix\src'
    Check 'd) a Jira key in a wt-<Repo>/<key> path still wins over the active run' ((Resolve-ActivityRunId -HintPath '' -Cwd $jiraPath) -eq 'abc-456') (Resolve-ActivityRunId -HintPath '' -Cwd $jiraPath)

    $env:AI_TASK_RUN_ID = 'Forced-Run'
    Check 'd) AI_TASK_RUN_ID still wins over everything' ((Resolve-ActivityRunId -HintPath '' -Cwd $inside) -eq 'forced-run')
    Remove-Item Env:\AI_TASK_RUN_ID -ErrorAction SilentlyContinue
}
catch {
    Write-Host "FAIL  unexpected error: $($_.Exception.Message)"
    Write-Host $_.ScriptStackTrace
    $failures++
}
finally {
    if ($null -eq $oldRuns) { Remove-Item Env:\AI_RUNS_DIR -ErrorAction SilentlyContinue } else { $env:AI_RUNS_DIR = $oldRuns }
    if ($null -eq $oldRunId) { Remove-Item Env:\AI_TASK_RUN_ID -ErrorAction SilentlyContinue } else { $env:AI_TASK_RUN_ID = $oldRunId }
    if ($null -eq $oldIngestUrl) { Remove-Item Env:\AI_RUNS_INGEST_URL -ErrorAction SilentlyContinue } else { $env:AI_RUNS_INGEST_URL = $oldIngestUrl }
    Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failures -gt 0) { Write-Host "$failures check(s) FAILED"; exit 1 }
Write-Host 'All checks passed'
