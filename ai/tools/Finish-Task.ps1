<#
.SYNOPSIS
  Ends a working turn of a task in one call: status, link check, then commit and push of the task docs.
.DESCRIPTION
  Runs Set-TaskStatus.ps1, Test-LogLinks.ps1 on the task folder and Publish-Docs.ps1 (task folder, tracking
  README, the plan folder for -Source plan, and any -Paths, all under the docs dir). Stops at the first failing step. Prints one JSON object
  with the failed step; exit 1 when anything failed, including the push.
.EXAMPLE
  pwsh -NoProfile -File ai/tools/Finish-Task.ps1 -Source jira -Id ABC-123 -Repo <repo> -Status "PR pending" -Next "review PR" -Owner "user" -Message "docs(jira): ABC-123 handover"
#>
param(
    [Parameter(Mandatory)][ValidateSet('plan', 'jira', 'review')][string]$Source,
    [Parameter(Mandatory)][string]$Id,
    [Parameter(Mandatory)][string]$Status,
    [Parameter(Mandatory)][string]$Message,
    [string]$Repo,
    [string]$Step,
    [string]$Next,
    [string]$Owner = 'AI',
    [string[]]$Paths,
    [switch]$NoPush,
    [string]$Root
)
. (Join-Path $PSScriptRoot 'lib/Common.ps1')

# Records the session's tokens and minutes for this task in a separate hidden process (Record-TaskUsage.ps1).
# Fire and forget: never waits, never fails this script.
function Start-TaskUsageRecord {
    if (-not $env:CLAUDE_CODE_SESSION_ID) { return }
    try {
        $argv = @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'Record-TaskUsage.ps1'), '-Source', $Source, '-Id', $loc.Id, '-Status', $Status)
        if ($Repo) { $argv += @('-Repo', $Repo) }
        Start-Process -FilePath (Get-Process -Id $PID).Path -ArgumentList ($argv | ForEach-Object { if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ } }) -WindowStyle Hidden | Out-Null
    }
    catch { }
}

$stage = 'setup'
try {
    $Root = Get-RepoRoot $Root
    $cfg = Get-ProjectConfig $Root
    if ($Source -eq 'jira') { $Id = $Id.ToLowerInvariant() }
    $loc = Get-TaskLocation -Cfg $cfg -Root $Root -Source $Source -Id $Id -Repo $Repo

    $stage = 'status'
    $statusArgs = @{ Source = $Source; Id = $loc.Id; Status = $Status; Owner = $Owner; Root = $Root }
    foreach ($name in 'Repo', 'Step', 'Next') {
        $value = Get-Variable -Name $name -ValueOnly
        if ($value) { $statusArgs[$name] = $value }
    }
    $set = & (Join-Path $PSScriptRoot 'Set-TaskStatus.ps1') @statusArgs | ConvertFrom-Json

    $stage = 'links'
    $global:LASTEXITCODE = 0
    $links = @(& (Join-Path $PSScriptRoot 'Test-LogLinks.ps1') -Path $loc.TaskDir -Root $Root)
    if ($LASTEXITCODE -ne 0) { throw ($links -join ' | ') }

    $stage = 'publish'
    $all = @($loc.TaskDir, $loc.ReadmeFile) + @($Paths | Where-Object { $_ })
    # The plan folder must be in the list, otherwise Publish-Docs.ps1 skips its plan-groups step.
    if ($loc.PlanFile) { $all += Split-Path -Parent $loc.PlanFile }
    $json = & (Join-Path $PSScriptRoot 'Publish-Docs.ps1') -Paths $all -Message $Message -NoPush:$NoPush -Root $Root
    $pub = $json | Select-Object -Last 1 | ConvertFrom-Json
    if (-not $pub.ok) { throw $pub.error }
    if ($pub.push.attempted -and -not $pub.push.ok) { throw "push failed: $($pub.push.detail)" }

    if ($Source -in @('jira', 'plan')) {
        try {
            . (Join-Path $PSScriptRoot 'lib/RunState.ps1')
            $runId = if ($Source -eq 'plan' -and $loc.Id -notmatch '^plan-') {
                ConvertTo-SafeRunId "plan-$($loc.Id)"
            } else {
                ConvertTo-SafeRunId $loc.Id
            }
            $isDone = ($Status -match '(?i)done|merged|closed|complete|pr\b|handover')
            [void](Update-AiRunState -RunId $runId -Patch @{
                    workflowStep  = $(if ($isDone) { 6 } else { 5 })
                    step          = $(if ($Step) { $Step } else { 'handover' })
                    status        = $(if ($isDone) { 'done' } else { 'running' })
                    summary       = $Status
                    activeAgents  = @()
                    logFile       = $loc.LogFile
                    needsDecision = [ordered]@{ required = ($Owner -match '(?i)user|human|người'); kind = $(if ($Owner -match '(?i)user|human|người') { 'user-action' } else { $null }); summary = $Next; where = $loc.LogFile; actionCommand = $null }
                })
            Add-AiRunEvent -RunId $runId -Phase 'handover' -Status 'ok' -Message "Finish-Task: $Status (next: $Next, owner: $Owner)."
        }
        catch { }
    }

    Start-TaskUsageRecord

    [pscustomobject]@{
        ok = $true; log = $loc.LogFile; readmeRowUpdated = $set.readmeRowUpdated; head = $pub.head
        pushed = [bool]$pub.push.ok; planGroups = $pub.planGroups
    } | ConvertTo-Json -Depth 5 -Compress
} catch {
    [pscustomobject]@{ ok = $false; step = $stage; error = $_.Exception.Message } | ConvertTo-Json -Compress
    exit 1
}
