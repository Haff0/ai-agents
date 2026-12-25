# Tests of ai/tools/Publish-RootRepo.ps1 on throwaway repos with a local bare remote; nothing real is pushed.
# Run: pwsh -NoProfile -File ai/tools/tests/Test-PublishRootRepo.ps1

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
$publish = Join-Path $root 'ai/tools/Publish-RootRepo.ps1'

$script:passed = 0
$script:failed = [Collections.Generic.List[string]]::new()
function Assert {
    param([string]$Name, [bool]$Condition, [string]$Detail = '')
    if ($Condition) { $script:passed++ } else { $script:failed.Add("$Name $Detail") }
}

$temp = Join-Path ([IO.Path]::GetTempPath()) ("publish-root-test-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
$saved = $env:AI_GIT_GATEWAY
$env:AI_GIT_GATEWAY = '1'
function G { param([string]$Dir) & git -C $Dir @args 2>&1 | Out-Null }

function New-Fixture {
    param([string]$Name)
    $bare = Join-Path $temp "$Name-remote.git"
    $ws = Join-Path $temp "$Name-ws"
    $other = Join-Path $temp "$Name-other"
    & git init --bare -b test-main $bare 2>&1 | Out-Null
    & git clone $bare $ws 2>&1 | Out-Null
    G $ws config user.email t@example.com; G $ws config user.name t
    G $ws checkout -b test-main
    Set-Content (Join-Path $ws 'a.txt') 'one'
    G $ws add -A; G $ws commit -m 'Initial commit'; G $ws push -u origin test-main
    return @{ Bare = $bare; Ws = $ws; Other = $other }
}

function Invoke-Publish {
    param([string]$Ws, [string[]]$Extra = @())
    $out = & pwsh -NoProfile -File $publish -Workspace $Ws -Branch test-main @Extra 2>&1
    $code = $LASTEXITCODE
    $json = $null
    try { $json = ($out | Where-Object { "$_".StartsWith('{') } | Select-Object -Last 1) | ConvertFrom-Json } catch { }
    return @{ Code = $code; Json = $json; Raw = ($out -join ' ') }
}

try {
    New-Item -ItemType Directory -Path $temp | Out-Null

    # 1. Nothing to push
    $f = New-Fixture 'clean'
    $r = Invoke-Publish $f.Ws
    Assert 'nothing: exit 0' ($r.Code -eq 0) $r.Raw
    Assert 'nothing: status' ($r.Json.status -eq 'nothing') $r.Raw
    Assert 'nothing: line' ($r.Json.line -eq 'Root repo: nothing to push') $r.Raw

    # 2. Other branch stops
    $f = New-Fixture 'branch'
    G $f.Ws checkout -b feature
    Set-Content (Join-Path $f.Ws 'b.txt') 'x'
    $r = Invoke-Publish $f.Ws
    Assert 'branch: exit 1' ($r.Code -eq 1) $r.Raw
    Assert 'branch: stopped' ($r.Json.status -eq 'stopped' -and $r.Json.line -match 'not test-main') $r.Raw

    # 3. Secret-like file stops, nothing committed
    $f = New-Fixture 'secret'
    Set-Content (Join-Path $f.Ws '.env') 'KEY=1'
    Set-Content (Join-Path $f.Ws 'ok.txt') 'ok'
    $r = Invoke-Publish $f.Ws
    Assert 'secret: exit 1' ($r.Code -eq 1) $r.Raw
    Assert 'secret: names the file' ($r.Json.line -match '\.env') $r.Raw
    $count = (& git -C $f.Ws rev-list --count HEAD 2>&1)
    Assert 'secret: no commit' ("$count".Trim() -eq '1') "count=$count"

    # 3b. A secret in an unpushed commit stops the push, even when nothing secret is pending
    $f = New-Fixture 'unpushed'
    New-Item -ItemType Directory -Path (Join-Path $f.Ws 'secrets') | Out-Null
    Set-Content (Join-Path $f.Ws 'secrets/db.uat.json') 'x'
    G $f.Ws add -A; G $f.Ws commit -m 'Add secret'
    Set-Content (Join-Path $f.Ws 'ok.txt') 'ok'
    $r = Invoke-Publish $f.Ws
    Assert 'unpushed secret: stopped' ($r.Code -eq 1 -and $r.Json.line -match 'secrets/db\.uat\.json') $r.Raw
    Assert 'unpushed secret: not pushed' ("$(& git -C $f.Bare rev-list --count test-main 2>&1)".Trim() -eq '1')

    # 4. Dry run changes nothing
    $f = New-Fixture 'dry'
    Set-Content (Join-Path $f.Ws 'docs.md') 'doc'
    $r = Invoke-Publish $f.Ws @('-DryRun')
    Assert 'dryrun: exit 0' ($r.Code -eq 0) $r.Raw
    Assert 'dryrun: status' ($r.Json.status -eq 'dryrun') $r.Raw
    Assert 'dryrun: no commit' ("$(& git -C $f.Ws rev-list --count HEAD 2>&1)".Trim() -eq '1')

    # 5. Valid change is committed (one line, no attribution) and pushed
    $f = New-Fixture 'ok'
    Set-Content (Join-Path $f.Ws 'c.txt') 'new'
    $r = Invoke-Publish $f.Ws @('-Message', 'Add c.txt for the test')
    Assert 'push: exit 0' ($r.Code -eq 0) $r.Raw
    Assert 'push: status' ($r.Json.status -eq 'pushed') $r.Raw
    Assert 'push: line' ($r.Json.line -eq 'Root repo pushed: Add c.txt for the test') $r.Raw
    $body = (& git -C $f.Ws log -1 --format=%B 2>&1) -join "`n"
    Assert 'push: one-line message' ($body.Trim() -eq 'Add c.txt for the test') $body
    Assert 'push: no attribution' ($body -notmatch '(?i)co-authored|generated with')
    $remoteHead = "$(& git -C $f.Bare rev-parse test-main 2>&1)".Trim()
    $localHead = "$(& git -C $f.Ws rev-parse HEAD 2>&1)".Trim()
    Assert 'push: remote has the commit' ($remoteHead -eq $localHead) "$remoteHead vs $localHead"

    # 5b. Generated message stays within 72 characters
    Set-Content (Join-Path $f.Ws 'd.txt') 'auto'
    $r = Invoke-Publish $f.Ws
    Assert 'auto message: pushed' ($r.Json.status -eq 'pushed' -and $r.Json.message.Length -le 72) $r.Raw

    # 5c. Bad messages are refused before any commit
    Set-Content (Join-Path $f.Ws 'e.txt') 'e'
    $r = Invoke-Publish $f.Ws @('-Message', "Add e`n`nCo-Authored-By: x")
    Assert 'bad message: stopped' ($r.Code -eq 1) $r.Raw
    $r = Invoke-Publish $f.Ws @('-Message', ('x' * 80))
    Assert 'long message: stopped' ($r.Code -eq 1 -and $r.Json.line -match '72') $r.Raw

    # 6. Rebase conflict: abort and stop
    $f = New-Fixture 'conflict'
    & git clone $f.Bare $f.Other 2>&1 | Out-Null
    G $f.Other config user.email t@example.com; G $f.Other config user.name t
    Set-Content (Join-Path $f.Other 'a.txt') 'remote change'
    G $f.Other add -A; G $f.Other commit -m 'Remote change'; G $f.Other push origin test-main
    Set-Content (Join-Path $f.Ws 'a.txt') 'local change'
    $r = Invoke-Publish $f.Ws @('-Message', 'Local change to a.txt')
    Assert 'conflict: exit 1' ($r.Code -eq 1) $r.Raw
    Assert 'conflict: stopped' ($r.Json.status -eq 'stopped' -and $r.Json.line -match 'rebase aborted') $r.Raw
    $state = "$(& git -C $f.Ws status --short --branch 2>&1)"
    Assert 'conflict: no rebase in progress' (-not (Test-Path (Join-Path $f.Ws '.git/rebase-merge')) -and -not (Test-Path (Join-Path $f.Ws '.git/rebase-apply'))) $state
    $remoteNow = "$(& git -C $f.Bare rev-parse test-main 2>&1)".Trim()
    $other = "$(& git -C $f.Other rev-parse HEAD 2>&1)".Trim()
    Assert 'conflict: remote untouched' ($remoteNow -eq $other)
}
finally {
    $env:AI_GIT_GATEWAY = $saved
    if (Test-Path $temp) { Remove-Item -Recurse -Force $temp -ErrorAction SilentlyContinue }
}

if ($script:failed.Count -gt 0) {
    Write-Host "FAILED: $($script:failed.Count) (passed $($script:passed))"
    $script:failed | ForEach-Object { Write-Host "  - $_" }
    exit 1
}
Write-Host "OK: $($script:passed) assertions passed"
