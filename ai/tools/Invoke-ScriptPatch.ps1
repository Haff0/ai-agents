# Plan 082 Phase 11: a text-only AI changes code by answering with a PowerShell patch script.
#
#   pwsh -NoProfile -File ai/tools/Invoke-ScriptPatch.ps1 -Worktree <dir> -Task "<text>" -Files a.cs,b.cs -Combo codex-pool/review/only-vibe
#   pwsh -NoProfile -File ai/tools/Invoke-ScriptPatch.ps1 -Worktree <dir> -TaskFile task.md -Target codex
#
# Flow: build a short prompt (task, the listed files with line numbers up to -MaxContextChars, the helper contract)
# -> ask the AI (gateway combo, or ask-ai.ps1 target) -> take the single ```powershell block -> save it as patch-NN.ps1
# -> validate it with the PowerShell parser (only Edit-PatchFile, Set-PatchFile, New-PatchFile, Remove-PatchFile with
# constant string arguments; no variables, pipelines, .NET, env, network, git) -> run it in a separate 'pwsh -NoProfile'
# whose working directory is the worktree. Edits are staged in memory and written only if the whole script succeeds.
# On a validation or run error the error (with the nearest similar lines for a missed Edit-PatchFile) goes back to the AI
# for a corrected script, at most -MaxFixRounds times.
#
# -DryRun validates and simulates the edits and prints the plan without writing. -AnswerFile (one or more files, used
# one per round) replaces the AI call; tests use it. -AllowAnyWorktree (tests only) accepts a directory with a .git
# entry outside <workspace>/<worktreesDir>.
# Prints one compact JSON line: ok, connection, patchFile, edits, diffStat, error, rounds (+ plan, usage when known).
# Exit code 0 when ok, 1 otherwise.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Worktree,
    [string]$Task,
    [string]$TaskFile,
    [string[]]$Files = @(),
    [string]$Combo,
    [string]$Target,
    [string]$Sensitivity = 'internal',
    [string[]]$AnswerFile,
    [ValidateRange(0, 5)][int]$MaxFixRounds = 2,
    [ValidateRange(1000, 400000)][int]$MaxContextChars = 30000,
    [string]$ArtifactsDir,
    [ValidateRange(10, 3600)][int]$TimeoutSec = 600,
    [switch]$DryRun,
    [switch]$AllowAnyWorktree
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib\ScriptPatch.ps1')
$workspace = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path

function Write-Result {
    param([bool]$Ok, [string]$Connection, [string]$PatchFile, [int]$Edits, $DiffStat, $Err, [int]$Rounds, $Plan, $Usage)
    $o = [ordered]@{ ok = $Ok; connection = $Connection; patchFile = $PatchFile; edits = $Edits; diffStat = $DiffStat; error = $Err; rounds = $Rounds }
    if ($DryRun) { $o.plan = @($Plan) }
    if ($Usage) { $o.usage = $Usage }
    [Console]::Out.WriteLine(($o | ConvertTo-Json -Compress -Depth 6))
    exit $(if ($Ok) { 0 } else { 1 })
}

function Invoke-Child {
    # Runs 'pwsh -NoProfile -File <file> <args>' and returns @{ ExitCode; Out; Err }; kills it on timeout.
    param([string]$File, [string[]]$ArgList = @(), [string]$WorkDir, [int]$Timeout)
    $psi = [Diagnostics.ProcessStartInfo]::new('pwsh')
    foreach ($a in @('-NoProfile', '-NonInteractive', '-File', $File) + $ArgList) { $psi.ArgumentList.Add($a) }
    $psi.WorkingDirectory = $WorkDir
    $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true; $psi.UseShellExecute = $false
    $p = [Diagnostics.Process]::Start($psi)
    $so = $p.StandardOutput.ReadToEndAsync(); $se = $p.StandardError.ReadToEndAsync()
    if (-not $p.WaitForExit($Timeout * 1000)) { try { $p.Kill($true) } catch {}; return @{ ExitCode = 124; Out = ''; Err = "timeout after ${Timeout}s" } }
    $p.WaitForExit()
    return @{ ExitCode = $p.ExitCode; Out = $so.Result; Err = $se.Result }
}

function Get-JsonFromText {
    param([string]$Text)
    $a = $Text.IndexOf('{'); $b = $Text.LastIndexOf('}')
    if ($a -lt 0 -or $b -le $a) { throw 'no JSON in output' }
    return ($Text.Substring($a, $b - $a + 1) | ConvertFrom-Json)
}

function Invoke-AiAnswer {
    # Returns @{ Text; Connection; Usage } or throws.
    param([string]$PromptPath, [int]$Round)
    if ($AnswerFile) {
        if ($Round -ge $AnswerFile.Count) { throw "no further answer file for round $($Round + 1)" }
        return @{ Text = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $AnswerFile[$Round]).Path); Connection = 'answer-file'; Usage = $null }
    }
    if ($Combo) {
        $gw = Join-Path $PSScriptRoot 'agent-gateway\scripts\agent-gateway.ps1'
        $r = Invoke-Child -File $gw -ArgList @('run', '--combo', $Combo, '--sensitivity', $Sensitivity, '--prompt-file', $PromptPath) -WorkDir $workspace -Timeout $TimeoutSec
        $j = Get-JsonFromText $r.Out
        if (-not $j.ok) { throw "gateway failed: $($j.error)" }
        return @{ Text = [string]$j.text; Connection = [string]$j.connection; Usage = $j.usage }
    }
    $ask = Join-Path $PSScriptRoot 'ask-ai.ps1'
    $r = Invoke-Child -File $ask -ArgList @('-Target', $Target, '-PromptFile', $PromptPath, '-TimeoutSec', [string]$TimeoutSec) -WorkDir $workspace -Timeout ($TimeoutSec + 30)
    $j = Get-JsonFromText $r.Out
    if (-not $j.ok) { throw "ask-ai failed: $($j.error)" }
    return @{ Text = [string]$j.summary; Connection = [string]$j.target; Usage = $j.usage }
}

$connection = ''; $patchFile = $null; $rounds = 0; $edits = 0; $plan = @(); $usage = $null
try {
    # ---- inputs
    # 'pwsh -File' passes "a,b" as one string: split it so several answer files work from the command line.
    if ($AnswerFile) { $AnswerFile = @($AnswerFile | ForEach-Object { $_ -split ',' } | Where-Object { $_ }) }
    if ($Files) { $Files = @($Files | ForEach-Object { $_ -split ',' } | Where-Object { $_ }) }
    if (-not $Task -and $TaskFile) { $Task = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $TaskFile).Path) }
    if (-not $AnswerFile) {
        if (-not $Task) { throw 'give -Task or -TaskFile' }
        if (([bool]$Combo) -eq ([bool]$Target)) { throw 'give exactly one of -Combo or -Target (or -AnswerFile)' }
    }
    if (-not (Test-Path -LiteralPath $Worktree -PathType Container)) { throw "worktree '$Worktree' does not exist" }
    $wt = (Resolve-Path -LiteralPath $Worktree).Path.TrimEnd('\', '/')
    if (-not (Test-Path -LiteralPath (Join-Path $wt '.git'))) { throw "'$wt' is not a git worktree (no .git entry)" }
    if (-not $AllowAnyWorktree) {
        $dirName = 'worktree'
        try { $pj = Get-Content -Raw (Join-Path $workspace 'ai\project.json') | ConvertFrom-Json; if ($pj.paths.worktreesDir) { $dirName = $pj.paths.worktreesDir } elseif ($pj.worktreesDir) { $dirName = $pj.worktreesDir } } catch {}
        $wtRoot = [IO.Path]::GetFullPath((Join-Path $workspace $dirName)).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
        if (-not ($wt + [IO.Path]::DirectorySeparatorChar).StartsWith($wtRoot, [StringComparison]::OrdinalIgnoreCase) -or ($wt + '\') -ieq $wtRoot) {
            throw "worktree must be a task checkout under '$wtRoot'"
        }
    }
    if (-not $ArtifactsDir) { $ArtifactsDir = Join-Path ([IO.Path]::GetTempPath()) ('script-patch-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 6)) }
    [void](New-Item -ItemType Directory -Force -Path $ArtifactsDir)
    $ArtifactsDir = (Resolve-Path -LiteralPath $ArtifactsDir).Path

    $basePrompt = $null
    if (-not $AnswerFile) { $basePrompt = Get-PatchPrompt -Task $Task -Root $wt -Files $Files -MaxContextChars $MaxContextChars }
    $prompt = $basePrompt
    $lastError = $null; $lastScript = $null
    $maxRounds = 1 + $MaxFixRounds

    for ($round = 0; $round -lt $maxRounds; $round++) {
        $rounds = $round + 1
        $lastError = $null
        try {
            if ($round -gt 0) {
                $prompt = $basePrompt + "`nYOUR PREVIOUS SCRIPT FAILED. Nothing was written. Error:`n$lastErrorText`nPrevious script:`n``````powershell`n$lastScript`n```````nReply with the full corrected script in exactly one ``````powershell block.`n"
            }
            $promptPath = Join-Path $ArtifactsDir ('prompt-{0:00}.md' -f $rounds)
            if (-not $AnswerFile) { [IO.File]::WriteAllText($promptPath, $prompt) }
            $ans = Invoke-AiAnswer -PromptPath $promptPath -Round $round
            $connection = $ans.Connection; if ($ans.Usage) { $usage = $ans.Usage }
            $script = Get-PatchScriptFromAnswer -Answer $ans.Text
            $lastScript = $script
            $patchFile = Join-Path $ArtifactsDir ('patch-{0:00}.ps1' -f $rounds)
            [IO.File]::WriteAllText($patchFile, $script)
            $check = Test-PatchScript -Script $script -Root $wt
            if (-not $check.Ok) { throw ('patch script rejected before running: ' + ($check.Errors -join '; ')) }
            $plan = @($check.Ops | ForEach-Object { "$($_.Op) $($_.Path)" })

            # ---- run in a separate process, working directory = worktree
            $lib = Join-Path $PSScriptRoot 'lib\ScriptPatch.ps1'
            $q = { param($s) "'" + $s.Replace("'", "''") + "'" }
            $wrapper = Join-Path $ArtifactsDir ('run-{0:00}.ps1' -f $rounds)
            $dry = if ($DryRun) { ' -DryRun' } else { '' }
            [IO.File]::WriteAllText($wrapper, @"
`$ErrorActionPreference = 'Stop'
. $(& $q $lib)
try {
    Start-PatchSession -Root $(& $q $wt)$dry
    . $(& $q $patchFile)
    Complete-PatchSession
} catch {
    [Console]::Error.WriteLine('PATCH-ERROR: ' + `$_.Exception.Message)
    exit 3
}
"@)
            $run = Invoke-Child -File $wrapper -WorkDir $wt -Timeout 120
            if ($run.ExitCode -ne 0) {
                $m = ($run.Err -split "\r?\n" | Where-Object { $_ -like 'PATCH-ERROR:*' } | Select-Object -First 1)
                if (-not $m) { $m = "run failed (exit $($run.ExitCode)): " + (($run.Err -split "\r?\n" | Select-Object -First 3) -join ' ') }
                throw ($m -replace '^PATCH-ERROR:\s*', '')
            }
            $edits = @($run.Out -split "\r?\n" | Where-Object { $_ -like 'PATCH-OP *' }).Count
            $lastError = $null
            break
        }
        catch {
            $lastError = $_.Exception.Message
            $lastErrorText = $lastError
        }
    }
    if ($lastError) { throw $lastError }

    # ---- diff --stat through the git gateway (best effort; new files are not part of it)
    $stat = $null
    if (-not $DryRun) {
        try {
            $g = Invoke-Child -File (Join-Path $PSScriptRoot 'git\Invoke-Git.ps1') -ArgList @('-C', $wt, 'diff', '--stat') -WorkDir $wt -Timeout 60
            if ($g.ExitCode -eq 0) { $stat = ($g.Out -split "\r?\n" | Where-Object { $_.Trim() } | Select-Object -Last 1) }
        } catch {}
    }
    Write-Result -Ok $true -Connection $connection -PatchFile $patchFile -Edits $edits -DiffStat $stat -Err $null -Rounds $rounds -Plan $plan -Usage $usage
}
catch {
    Write-Result -Ok $false -Connection $connection -PatchFile $patchFile -Edits 0 -DiffStat $null -Err $_.Exception.Message -Rounds $rounds -Plan $plan -Usage $usage
}
