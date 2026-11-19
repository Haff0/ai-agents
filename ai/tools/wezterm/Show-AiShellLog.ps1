# Plan 047 Phase 4: view the shell audit log written by ai/hooks/shell-audit-hook.ps1.
#   .\Show-AiShellLog.ps1                              # today, table
#   .\Show-AiShellLog.ps1 -Date 2026-10-27 -Decision warned
#   .\Show-AiShellLog.ps1 -Date all -Session 43e124f6 -Format Jsonl
# Command records are joined with their result record (routed commands) by command_id.
param(
    [string]$Date = (Get-Date).ToString('yyyy-MM-dd'),   # yyyy-MM-dd, or 'all'
    [string]$Session = '',                               # prefix of session_id
    [string]$Ai = '',                                    # only 'claude' is recorded today
    [ValidateSet('', 'allowed', 'warned', 'blocked')][string]$Decision = '',
    [ValidateSet('Table', 'Jsonl')][string]$Format = 'Table',
    [string]$Dir = $(if ($env:AI_SHELL_AUDIT_DIR) { $env:AI_SHELL_AUDIT_DIR } else { Join-Path $env:LOCALAPPDATA 'AITool\audit' })
)

$files = @()
if (Test-Path -LiteralPath $Dir) {
    $files = @(Get-ChildItem -LiteralPath $Dir -Filter '*.jsonl' | Where-Object { $Date -eq 'all' -or $_.BaseName -eq $Date } | Sort-Object Name)
}

$records = @()
foreach ($f in $files) {
    foreach ($line in [IO.File]::ReadAllLines($f.FullName, [Text.Encoding]::UTF8)) {
        if ($line.Trim()) { $records += ($line | ConvertFrom-Json) }
    }
}

$results = @{}
foreach ($r in $records | Where-Object { $_.type -eq 'result' -and $_.command_id }) { $results[$r.command_id] = $r }

$rows = foreach ($c in $records | Where-Object { $_.type -eq 'command' }) {
    if ($Session -and -not ([string]$c.session_id).StartsWith($Session)) { continue }
    if ($Ai -and $c.ai -ne $Ai) { continue }
    if ($Decision -and $c.decision -ne $Decision) { continue }
    $res = if ($c.command_id) { $results[$c.command_id] } else { $null }
    [pscustomobject][ordered]@{
        Time     = ([datetimeoffset]$c.ts).ToLocalTime().ToString('yyyy-MM-dd HH:mm:ss')
        Ai       = $c.ai
        Session  = ([string]$c.session_id).Substring(0, [Math]::Min(8, ([string]$c.session_id).Length))
        Tool     = $c.tool
        Decision = $c.decision
        Rules    = (@($c.rules) -join ',')
        Routed   = [bool]$c.routed
        Exit     = if ($res) { $res.exit_code } else { $null }
        Cwd      = $c.cwd
        Command  = $c.command
        # PowerShell 7 ConvertFrom-Json turns an ISO timestamp string into [datetime]; restore the original text.
        Output   = if (-not $res) { $null } elseif ($res.output -is [datetime]) { $res.output.ToString('o') } else { $res.output }
    }
}
$rows = @($rows)

if ($Format -eq 'Jsonl') {
    foreach ($r in $rows) { $r | ConvertTo-Json -Compress }
}
else {
    if ($rows.Count -eq 0) { Write-Host "No audit records for date '$Date' in $Dir" }
    else {
        $rows | Select-Object Time, Session, Tool, Decision, Routed, Exit, @{ n = 'Command'; e = { ($_.Command -replace '\s+', ' ').Substring(0, [Math]::Min(90, ($_.Command -replace '\s+', ' ').Length)) } } | Format-Table -AutoSize -Wrap | Out-String -Width 220 | Write-Host
    }
}

# Footer goes to the host stream so Jsonl output stays machine-readable.
$bytes = 0
if (Test-Path -LiteralPath $Dir) { $bytes = [long](Get-ChildItem -LiteralPath $Dir -Filter '*.jsonl' | Measure-Object Length -Sum).Sum }
Write-Host ("{0} command(s) shown; audit dir {1} holds {2:N1} KB (never auto-deleted)." -f $rows.Count, $Dir, ($bytes / 1KB))
Write-Host 'Scope: only Claude is recorded. Codex, Gemini, Copilot, Cursor, Cline and Windsurf are NOT controlled (no hook).'
