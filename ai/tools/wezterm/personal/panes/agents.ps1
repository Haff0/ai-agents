# Claude sessions seen today. Two sources:
#  - audit log: every shell command Claude runs (session id, working directory, time)
#  - hook state files (%LOCALAPPDATA%\AiKit\agents\<session>.json) written by agent-state.exe from the Claude Code hooks
#    UserPromptSubmit (working), Notification (waiting for you) and Stop (idle).
# waiting = Claude asked for permission/input and nothing ran since. working = prompt running or a command in the last
# 2 minutes. idle = finished its turn. quiet = nothing for 30 minutes.
param([string]$Repo)
$now = Get-Date
$dirName = if ($env:AI_SHELL_AUDIT_DIR) { $env:AI_SHELL_AUDIT_DIR } else { Join-Path $env:LOCALAPPDATA 'AiKit\audit' }
$stateDir = if ($env:AI_AGENT_STATE_DIR) { $env:AI_AGENT_STATE_DIR } else { Join-Path $env:LOCALAPPDATA 'AiKit\agents' }

$audit = @{}
$f = Join-Path $dirName ($now.ToString('yyyy-MM-dd') + '.jsonl')
if (Test-Path -LiteralPath $f) {
    $recs = @(Get-Content -LiteralPath $f | ForEach-Object { try { $_ | ConvertFrom-Json } catch { } } | Where-Object { $_.type -eq 'command' -and $_.session_id })
    foreach ($g in ($recs | Group-Object session_id)) {
        $last = $g.Group | Sort-Object { [datetime]$_.ts } | Select-Object -Last 1
        $audit[$g.Name] = [pscustomobject]@{ At = [datetime]$last.ts; Cwd = [string]$last.cwd; Cmd = ([string]$last.command); Count = $g.Count }
    }
}
$hook = @{}
if (Test-Path -LiteralPath $stateDir) {
    foreach ($sf in Get-ChildItem -LiteralPath $stateDir -Filter *.json -File -ErrorAction SilentlyContinue) {
        try { $o = Get-Content -LiteralPath $sf.FullName -Raw | ConvertFrom-Json; $hook[$o.session_id] = $o } catch { }
    }
}
$ids = @($audit.Keys) + @($hook.Keys) | Select-Object -Unique
$rows = foreach ($id in $ids) {
    $a = $audit[$id]; $h = $hook[$id]
    $hookAt = if ($h) { [DateTimeOffset]::FromUnixTimeSeconds([long]$h.epoch).LocalDateTime } else { $null }
    $at = @($a.At, $hookAt | Where-Object { $_ }) | Sort-Object | Select-Object -Last 1
    if (-not $at) { continue }
    $age = $now - $at
    if ($age.TotalHours -gt 3) { continue }
    $cmdAfterHook = $a -and $hookAt -and $a.At -gt $hookAt.AddSeconds(2)
    $state = 'quiet'; $detail = ''
    if ($h -and $h.state -eq 'waiting' -and -not $cmdAfterHook -and $age.TotalHours -lt 3) { $state = 'waiting'; $detail = [string]$h.message }
    elseif ($age.TotalMinutes -lt 2) { $state = 'working' }
    elseif ($h -and $h.state -eq 'working' -and $age.TotalMinutes -lt 10) { $state = 'working' }
    elseif ($age.TotalMinutes -lt 30) { $state = 'idle' }
    if (-not $detail -and $a) { $detail = ($a.Cmd -replace '\s+', ' ').Trim() }
    if ($detail.Length -gt 60) { $detail = $detail.Substring(0, 60) + '...' }
    $cwd = if ($h -and $h.cwd) { [string]$h.cwd } elseif ($a) { $a.Cwd } else { '' }
    $leaf = if ($cwd) { Split-Path ($cwd -replace '/', '\') -Leaf } else { '?' }
    if ($leaf.Length -gt 28) { $leaf = $leaf.Substring(0, 27) + '~' }
    $ageText = if ($age.TotalMinutes -lt 1) { '{0}s' -f [int]$age.TotalSeconds } elseif ($age.TotalHours -lt 1) { '{0}m' -f [int]$age.TotalMinutes } else { '{0}h{1}m' -f [int]$age.TotalHours, $age.Minutes }
    $rank = @{ waiting = 0; working = 1; idle = 2; quiet = 3 }[$state]
    [pscustomobject]@{ State = $state; Where = $leaf; Count = $(if ($a) { $a.Count } else { 0 }); Age = $ageText; Detail = $detail; Rank = $rank; Sort = $age.TotalSeconds }
}
$rows = @($rows | Sort-Object Rank, Sort | Select-Object -First 10)
if (-not $rows) { 'No Claude session active in the last 3 hours.'; return }
'{0,-8} {1,-28} {2,5}  {3,6}  {4}' -f 'STATE', 'WHERE', 'CMDS', 'LAST', 'DETAIL'
foreach ($r in $rows) { '{0,-8} {1,-28} {2,5}  {3,6}  {4}' -f $r.State, $r.Where, $r.Count, $r.Age, $r.Detail }
