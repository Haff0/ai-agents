# Git-clean worktree run registration and sticky session -> runId routing.
# Compatible with Windows PowerShell 5.1 and PowerShell 7.

if (-not (Get-Command Get-AiRunsRoot -ErrorAction SilentlyContinue)) {
    . (Join-Path $PSScriptRoot 'RunState.ps1')
}

$script:RunRoutingUtf8 = [System.Text.UTF8Encoding]::new($false)

function Test-PathInsideDir {
    param([string]$Path, [string]$Dir)
    if ([string]::IsNullOrWhiteSpace($Path) -or [string]::IsNullOrWhiteSpace($Dir)) { return $false }
    $p = ($Path.Trim() -replace '/', '\').TrimEnd('\').ToLowerInvariant()
    $d = ($Dir.Trim() -replace '/', '\').TrimEnd('\').ToLowerInvariant()
    if (-not $d) { return $false }
    return ($p -eq $d) -or $p.StartsWith($d + '\')
}

function Get-NormalizedFullPath {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) { return '' }
    try { return [IO.Path]::GetFullPath($Path.Trim()).TrimEnd('\', '/') }
    catch { return $Path.Trim().TrimEnd('\', '/') }
}

function Enter-AiRoutingLock {
    param([int]$TimeoutMs = 1500)
    $mutex = $null
    $held = $false
    try {
        $mutex = New-Object System.Threading.Mutex($false, 'Local\AiKitRunRouting')
        try { $held = $mutex.WaitOne($TimeoutMs) }
        catch [System.Threading.AbandonedMutexException] { $held = $true }
    }
    catch { }
    return @{ Mutex = $mutex; Held = $held }
}

function Exit-AiRoutingLock {
    param($Lock)
    if (-not $Lock -or -not $Lock.Mutex) { return }
    try { if ($Lock.Held) { $Lock.Mutex.ReleaseMutex() } } catch { }
    try { $Lock.Mutex.Dispose() } catch { }
}

function Read-JsonArraySafe {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return @() }
    try {
        $raw = [IO.File]::ReadAllText($Path, $script:RunRoutingUtf8)
        if ([string]::IsNullOrWhiteSpace($raw)) { return @() }
        $parsed = $raw | ConvertFrom-Json
        if ($null -eq $parsed) { return @() }
        return @($parsed)
    }
    catch { return @() }
}

function Resolve-WorktreeGitDir {
    param([string]$Worktree)
    if ([string]::IsNullOrWhiteSpace($Worktree)) { return $null }
    $dotGit = Join-Path $Worktree '.git'
    if (Test-Path -LiteralPath $dotGit -PathType Container) { return (Get-NormalizedFullPath $dotGit) }
    if (-not (Test-Path -LiteralPath $dotGit -PathType Leaf)) { return $null }
    try {
        $first = ([IO.File]::ReadAllLines($dotGit, $script:RunRoutingUtf8) | Select-Object -First 1)
        if ($first -notmatch '^\s*gitdir:\s*(.+?)\s*$') { return $null }
        $rawDir = $Matches[1]
        $resolved = if ([IO.Path]::IsPathRooted($rawDir)) { $rawDir } else { Join-Path $Worktree $rawDir }
        $full = Get-NormalizedFullPath $resolved
        if (Test-Path -LiteralPath $full -PathType Container) { return $full }
    }
    catch { }
    return $null
}

function Test-EntryWithinDays {
    param($Entry, [DateTime]$CutoffUtc)
    if (-not $Entry -or -not $Entry.updatedAt) { return $false }
    try {
        $ts = ([DateTimeOffset]::Parse([string]$Entry.updatedAt)).UtcDateTime
        return ($ts -ge $CutoffUtc)
    }
    catch { return $false }
}

function Register-AiWorktreeRun {
    param(
        [Parameter(Mandatory)][string]$RunId,
        [Parameter(Mandatory)][string]$Worktree,
        [string]$Key = '',
        [string]$Source = 'jira',
        [string]$Repo = '',
        [string]$Branch = ''
    )
    $safeRunId = ConvertTo-SafeRunId $RunId
    $normWt = Get-NormalizedFullPath $Worktree
    if (-not $normWt) { return }
    $nowUtc = (Get-Date).ToUniversalTime()
    $nowIso = $nowUtc.ToString('o')
    $entry = [ordered]@{
        worktree  = $normWt
        runId     = $safeRunId
        key       = $Key
        source    = $Source
        repo      = $Repo
        branch    = $Branch
        updatedAt = $nowIso
    }

    $regPath = Join-Path (Get-AiRunsRoot) '_worktrees.json'
    $lock = Enter-AiRoutingLock
    try {
        $cutoff = $nowUtc.AddDays(-14)
        $existing = @(Read-JsonArraySafe -Path $regPath | Where-Object {
            (Test-EntryWithinDays -Entry $_ -CutoffUtc $cutoff) -and
            ((Get-NormalizedFullPath ([string]$_.worktree)).ToLowerInvariant() -ne $normWt.ToLowerInvariant())
        })
        $list = @($existing) + @([pscustomobject]$entry)
        Write-Utf8Atomic -Path $regPath -Content (ConvertTo-Json -InputObject @($list) -Depth 4)
    }
    finally { Exit-AiRoutingLock -Lock $lock }

    $gitDir = Resolve-WorktreeGitDir -Worktree $normWt
    if ($gitDir) {
        $markerPath = Join-Path $gitDir 'aikit-run.json'
        Write-Utf8Atomic -Path $markerPath -Content ($entry | ConvertTo-Json -Depth 4)
    }

    $patch = @{ worktree = $normWt }
    if ($Key) { $patch.key = $Key }
    if ($Repo) { $patch.repo = $Repo }
    if ($Branch) { $patch.branch = $Branch }
    [void](Update-AiRunState -RunId $safeRunId -Patch $patch)
    Set-ActiveAiRun -RunId $safeRunId -Key $Key -Repo $Repo -Worktree $normWt
}

function Set-AiSessionRun {
    param(
        [Parameter(Mandatory)][string]$SessionId,
        [Parameter(Mandatory)][string]$RunId,
        [string]$Worktree = '',
        [int]$TtlHours = 6,
        [DateTime]$NowUtc = [DateTime]::UtcNow
    )
    if ([string]::IsNullOrWhiteSpace($SessionId) -or [string]::IsNullOrWhiteSpace($RunId)) { return }
    $sessPath = Join-Path (Get-AiRunsRoot) '_sessions.json'
    $cutoff = $NowUtc.AddHours(-$TtlHours)
    $rec = [pscustomobject][ordered]@{
        sessionId = $SessionId.Trim()
        runId     = ConvertTo-SafeRunId $RunId
        worktree  = Get-NormalizedFullPath $Worktree
        updatedAt = $NowUtc.ToString('o')
    }
    $lock = Enter-AiRoutingLock
    try {
        $kept = @(Read-JsonArraySafe -Path $sessPath | Where-Object {
            (Test-EntryWithinDays -Entry $_ -CutoffUtc $cutoff) -and
            ([string]$_.sessionId -ne $rec.sessionId)
        })
        $list = @($kept) + @($rec)
        Write-Utf8Atomic -Path $sessPath -Content (ConvertTo-Json -InputObject @($list) -Depth 4)
    }
    finally { Exit-AiRoutingLock -Lock $lock }
}

function Get-AiSessionRun {
    param(
        [Parameter(Mandatory)][string]$SessionId,
        [int]$TtlHours = 6,
        [DateTime]$NowUtc = [DateTime]::UtcNow
    )
    if ([string]::IsNullOrWhiteSpace($SessionId)) { return $null }
    $sessPath = Join-Path (Get-AiRunsRoot) '_sessions.json'
    $cutoff = $NowUtc.AddHours(-$TtlHours)
    $target = $SessionId.Trim()
    foreach ($entry in (Read-JsonArraySafe -Path $sessPath)) {
        if ([string]$entry.sessionId -ne $target) { continue }
        if (-not (Test-EntryWithinDays -Entry $entry -CutoffUtc $cutoff)) { return $null }
        if ($entry.runId) { return [string]$entry.runId }
    }
    return $null
}

function Find-WorktreeRunByRegistry {
    param([string]$CandidatePath)
    if ([string]::IsNullOrWhiteSpace($CandidatePath)) { return $null }
    $regPath = Join-Path (Get-AiRunsRoot) '_worktrees.json'
    $bestLen = -1
    $bestRunId = $null
    foreach ($entry in (Read-JsonArraySafe -Path $regPath)) {
        $wt = [string]$entry.worktree
        if (-not (Test-PathInsideDir -Path $CandidatePath -Dir $wt)) { continue }
        if ($wt.Length -gt $bestLen -and $entry.runId) {
            $bestLen = $wt.Length
            $bestRunId = [string]$entry.runId
        }
    }
    return $bestRunId
}

function Find-WorktreeRunByGitDir {
    param([string]$CandidatePath)
    $cur = Get-NormalizedFullPath $CandidatePath
    if (-not $cur) { return $null }
    if (Test-Path -LiteralPath $cur -PathType Leaf) { $cur = Split-Path -Parent $cur }
    while ($cur) {
        $gitDir = Resolve-WorktreeGitDir -Worktree $cur
        if ($gitDir) {
            $marker = Join-Path $gitDir 'aikit-run.json'
            if (Test-Path -LiteralPath $marker -PathType Leaf) {
                try {
                    $doc = [IO.File]::ReadAllText($marker, $script:RunRoutingUtf8) | ConvertFrom-Json
                    if ($doc -and $doc.runId) { return [string]$doc.runId }
                }
                catch { }
            }
            return $null
        }
        $parent = Split-Path -Parent $cur
        if (-not $parent -or $parent -eq $cur) { break }
        $cur = $parent
    }
    return $null
}

function Find-RegexRunId {
    param([string]$CandidatePath)
    if ([string]::IsNullOrWhiteSpace($CandidatePath)) { return $null }
    $mJira = [regex]::Match($CandidatePath, '(?i)(?:wt-[^\\/]+[\\/]|jt-[^\\/]+[\\/])([a-z]{2,10}-\d{2,6})(?:$|[\\/._-])')
    if ($mJira.Success) { return $mJira.Groups[1].Value.ToLowerInvariant() }
    $mPlan = [regex]::Match($CandidatePath, '(?i)wt-[^\\/]+[\\/](plan-\d{3}[a-z0-9._-]*)')
    if ($mPlan.Success) { return (ConvertTo-SafeRunId $mPlan.Groups[1].Value) }
    return $null
}

function Resolve-RunRoute {
    param(
        [string]$HintPath = '',
        [string]$Cwd = '',
        [string]$SessionId = '',
        [DateTime]$NowUtc = [DateTime]::UtcNow
    )
    if ($env:AI_TASK_RUN_ID) { return (ConvertTo-SafeRunId $env:AI_TASK_RUN_ID) }

    $candidates = @($HintPath, $Cwd) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
    foreach ($c in $candidates) {
        $matched = Find-WorktreeRunByRegistry -CandidatePath $c
        if (-not $matched) { $matched = Find-WorktreeRunByGitDir -CandidatePath $c }
        if ($matched) {
            if ($SessionId) { Set-AiSessionRun -SessionId $SessionId -RunId $matched -Worktree $c -NowUtc $NowUtc }
            return $matched
        }
    }

    foreach ($c in $candidates) {
        $matched = Find-RegexRunId -CandidatePath $c
        if ($matched) {
            if ($SessionId) { Set-AiSessionRun -SessionId $SessionId -RunId $matched -NowUtc $NowUtc }
            return $matched
        }
    }

    if ($SessionId) {
        $sticky = Get-AiSessionRun -SessionId $SessionId -NowUtc $NowUtc
        if ($sticky) { return $sticky }
    }

    $active = Get-ActiveAiRun
    if ($active -and $active.runId -and $active.PSObject.Properties['worktree'] -and -not [string]::IsNullOrWhiteSpace([string]$active.worktree)) {
        foreach ($c in @($Cwd, $HintPath)) {
            if (Test-PathInsideDir -Path $c -Dir ([string]$active.worktree)) { return [string]$active.runId }
        }
    }

    return ('_session-' + $NowUtc.ToString('yyyy-MM-dd'))
}
