# Manual regression checks for gateway activity. This file is intentionally not run by the implementation task.
$ErrorActionPreference = 'Stop'
$lib = Join-Path $PSScriptRoot '..\lib'
. (Join-Path $lib 'AiActivityHelper.ps1')
$old = @{
    AI_RUNS_DIR = $env:AI_RUNS_DIR; AI_CALLER = $env:AI_CALLER; AI_TASK_RUN_ID = $env:AI_TASK_RUN_ID
    AI_SKIP_ACTIVITY = $env:AI_SKIP_ACTIVITY; AI_HOOK_LOGGED = $env:AI_HOOK_LOGGED
}
$env:AI_RUNS_DIR = Join-Path ([IO.Path]::GetTempPath()) ('gateway-activity-' + [guid]::NewGuid().ToString('N'))
$env:AI_CALLER = 'agy'; $env:AI_TASK_RUN_ID = 'test-run'; Remove-Item Env:AI_SKIP_ACTIVITY -ErrorAction SilentlyContinue; Remove-Item Env:AI_HOOK_LOGGED -ErrorAction SilentlyContinue
try {
    Write-GatewayActivity -Category invoke -Tool test -Target 'safe' -Cwd (Get-Location).Path
    $activityFile = Join-Path $env:AI_RUNS_DIR 'test-run\activity.jsonl'
    $lines = @(Get-Content -LiteralPath $activityFile)
    if ($lines.Count -ne 1 -or ($lines[0] | ConvertFrom-Json).ai -ne 'agy') { throw 'AI_CALLER activity was not recorded.' }

    $env:AI_SKIP_ACTIVITY = '1'
    Write-GatewayActivity -Category invoke -Tool test -Target skipped
    if (@(Get-Content -LiteralPath $activityFile).Count -ne 1) { throw 'AI_SKIP_ACTIVITY did not suppress activity.' }
    Remove-Item Env:AI_SKIP_ACTIVITY

    $env:AI_HOOK_LOGGED = '1'
    Write-GatewayActivity -Category shell -Tool test -Target duplicate
    Write-GatewayActivity -Category shell -Tool test -Target blocked -Verdict blocked -Status blocked
    $lines = @(Get-Content -LiteralPath $activityFile)
    if ($lines.Count -ne 2 -or ($lines[1] | ConvertFrom-Json).target -ne 'blocked') { throw 'Hook duplicate guard behavior is incorrect.' }
    Remove-Item Env:AI_HOOK_LOGGED

    Write-GatewayActivity -Category read -Tool test -Target 'password=example-secret'
    $last = (Get-Content -LiteralPath $activityFile | Select-Object -Last 1) | ConvertFrom-Json
    if ($last.target -match 'example-secret') { throw 'Activity target secret was not masked.' }

    $fixture = @(
        '{"type":"assistant","message":{"content":[{"type":"text","text":"Reading"},{"type":"tool_use","id":"1","name":"Read","input":{"file_path":"a.txt"}},{"type":"tool_use","id":"2","name":"Bash","input":{"command":"git status"}}]}}',
        '{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"1","content":"ok"}]}}'
    )
    . (Join-Path $lib 'ClaudeStreamEvents.ps1')
    $events = @($fixture | ForEach-Object { ConvertFrom-ClaudeEventLine -Line $_ })
    if ($events[0].Text -notlike 'Reading*' -or $events[0].Activities.Count -ne 2 -or $events[1].Activities.Count -ne 0) { throw 'Claude stream fixture parsing failed.' }
    $env:AI_SKIP_ACTIVITY = '1'
    $gateway = Join-Path $PSScriptRoot '..\git\Invoke-Git.ps1'
    $gitOutput = @(& pwsh -NoProfile -File $gateway -C (Get-Location).Path --version)
    if ($LASTEXITCODE -ne 0 -or $gitOutput.Count -ne 1 -or $gitOutput[0] -notmatch '^git version ') { throw 'Invoke-Git stdout was changed by activity logging.' }
}
finally {
    if ($env:AI_RUNS_DIR -and $env:AI_RUNS_DIR -like '*gateway-activity-*') { Remove-Item -LiteralPath $env:AI_RUNS_DIR -Force -Recurse -ErrorAction SilentlyContinue }
    foreach ($name in $old.Keys) {
        if ($null -eq $old[$name]) { Remove-Item "Env:$name" -ErrorAction SilentlyContinue } else { Set-Item "Env:$name" $old[$name] }
    }
}
