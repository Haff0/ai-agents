# Tests for ai/hooks/budget-guard-hook.ps1 with a fake transcript and a temporary state folder.
# Run: pwsh -NoProfile -File ai/tools/tests/Test-BudgetGuard.ps1   (exit 1 when a check fails)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\..\hooks\budget-guard-hook.ps1')

$script:Failed = 0
function Assert-That {
    param([bool]$Condition, [string]$Name)
    if ($Condition) { Write-Output "PASS $Name" } else { Write-Output "FAIL $Name"; $script:Failed++ }
}

$work = Join-Path ([IO.Path]::GetTempPath()) ("budget-test-" + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $work
$env:AI_BUDGET_DIR = Join-Path $work 'state'
$root = Join-Path $work 'ws'
$null = New-Item -ItemType Directory -Path (Join-Path $root 'ai')
'{ "budget": { "minutes": 30, "tokens": 0 } }' | Set-Content -Encoding UTF8 (Join-Path $root 'ai\project.json')
$session = 'sess-1'
$transcript = Join-Path $work "$session.jsonl"

function New-AssistantLine {
    param([string]$Id, [int]$In, [int]$Write, [int]$Read, [int]$Out)
    $u = @{ input_tokens = $In; cache_creation_input_tokens = $Write; cache_read_input_tokens = $Read; output_tokens = $Out }
    return (@{ type = 'assistant'; message = @{ id = $Id; role = 'assistant'; usage = $u; content = @() } } | ConvertTo-Json -Compress -Depth 5)
}
function Add-Line { param([string]$Path, [string]$Line) [IO.File]::AppendAllText($Path, $Line + "`n") }
function New-Payload { param([string]$Prompt) @{ session_id = $session; transcript_path = $transcript; prompt = $Prompt; tool_name = 'Read' } | ConvertTo-Json -Compress }

try {
    # Parsing
    $p = ConvertFrom-BudgetText "fix it`nbudget: 20m 300k"
    Assert-That ($p.Minutes -eq 20 -and $p.Tokens -eq 300000) 'parse minutes and tokens'
    Assert-That ((ConvertFrom-BudgetText 'budget: 1.5h').Minutes -eq 90) 'parse hours'
    Assert-That ((ConvertFrom-BudgetText 'budget: off').Off) 'parse off'
    Assert-That ($null -eq (ConvertFrom-BudgetText 'no limit here')) 'no budget line'
    Assert-That ($null -eq (ConvertFrom-BudgetText 'budget: soon')) 'unknown value ignored'

    # Usage before the prompt is not counted
    Add-Line $transcript (New-AssistantLine 'old' 100 900000 0 100)
    $r = Start-TurnBudget -RawJson (New-Payload 'do it budget: 10k') -Root $root
    Assert-That ($r.StdOut -like '*Turn budget: 30 min, 10k new tokens*') 'start tells the model (default minutes, prompt tokens)'
    Assert-That ((Invoke-BudgetGuard -RawJson (New-Payload '')).ExitCode -eq 0) 'allowed at start'

    # Streaming duplicates of one id count once (largest value); cache reads are ignored
    Add-Line $transcript (New-AssistantLine 'm1' 10 2000 500000 10)
    Add-Line $transcript (New-AssistantLine 'm1' 10 2000 500000 900)
    Assert-That ((Invoke-BudgetGuard -RawJson (New-Payload '')).ExitCode -eq 0) 'under budget after one call'
    $state = Read-BudgetState (Get-BudgetStatePath $session)
    Assert-That ([long]$state.Calls['m1'] -eq 2910) 'one id counted once with its largest value'

    # Subagent transcript counts too and pushes the turn over
    $subDir = Join-Path $work "$session\subagents"
    $null = New-Item -ItemType Directory -Path $subDir -Force
    Add-Line (Join-Path $subDir 'agent-a.jsonl') (New-AssistantLine 's1' 5 6000 0 2000)
    $g = Invoke-BudgetGuard -RawJson (New-Payload '')
    Assert-That ($g.ExitCode -eq 0 -and $g.StdOut -like '*Turn budget used up*') 'warned once over tokens (subagent counted)'
    Assert-That (-not (Invoke-BudgetGuard -RawJson (New-Payload '')).StdOut) 'over-budget warning is given only once'

    # A partial last line is not read until it is complete
    $r = Start-TurnBudget -RawJson (New-Payload 'budget: 10k') -Root $root
    [IO.File]::AppendAllText($transcript, (New-AssistantLine 'm2' 0 20000 0 0))
    Assert-That ((Invoke-BudgetGuard -RawJson (New-Payload '')).ExitCode -eq 0) 'partial line ignored and new prompt resets the budget'
    [IO.File]::AppendAllText($transcript, "`n")
    Assert-That ((Invoke-BudgetGuard -RawJson (New-Payload '')).StdOut -like '*used up*') 'line counted once complete'

    # Over time
    $path = Get-BudgetStatePath $session
    $null = Start-TurnBudget -RawJson (New-Payload 'budget: 1m') -Root $root
    $s = Read-BudgetState $path
    $s.StartTicks = [DateTime]::UtcNow.AddMinutes(-2).Ticks
    Save-BudgetState $path $s
    $g = Invoke-BudgetGuard -RawJson (New-Payload '')
    Assert-That ($g.ExitCode -eq 0 -and $g.StdOut -like '*used up*') 'warned once over time'

    # Off removes the state; no state means no limit
    $r = Start-TurnBudget -RawJson (New-Payload 'budget: off') -Root $root
    Assert-That (-not (Test-Path -LiteralPath $path) -and -not $r.StdOut) 'off removes the budget'
    Assert-That ((Invoke-BudgetGuard -RawJson (New-Payload '')).ExitCode -eq 0) 'no state, no block'

    # Through the dispatcher: over budget never blocks, nor does a broken payload (advisory)
    $null = Start-TurnBudget -RawJson (New-Payload 'budget: 1k') -Root $root
    Add-Line $transcript (New-AssistantLine 'm3' 0 5000 0 0)
    . (Join-Path $PSScriptRoot '..\..\hooks\pre-tool-hook.ps1')
    $hook = $script:Hooks | Where-Object { $_.Name -eq 'budget-guard' }
    Assert-That ((Invoke-OneHook $hook (New-Payload '') 'Read').ExitCode -eq 0) 'dispatcher entry does not block'
    Assert-That ((Invoke-OneHook $hook 'not json' 'Read').ExitCode -ne 2) 'hook failure does not block'
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item Env:\AI_BUDGET_DIR -ErrorAction SilentlyContinue
}
if ($script:Failed -gt 0) { Write-Output "$script:Failed check(s) failed"; exit 1 }
Write-Output 'All budget-guard checks passed'
