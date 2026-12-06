# Tests of ai/tools/Test-IsolationReady.ps1 on a throwaway repo with a local bare remote.
# Run: pwsh -NoProfile -File ai/tools/tests/Test-IsolationReady.ps1

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
$script = Join-Path $root 'ai/tools/Test-IsolationReady.ps1'

$script:passed = 0
$script:failed = [Collections.Generic.List[string]]::new()
function Assert {
    param([string]$Name, [bool]$Condition, [string]$Detail = '')
    if ($Condition) { $script:passed++ } else { $script:failed.Add("$Name $Detail") }
}

$temp = Join-Path ([IO.Path]::GetTempPath()) ("isolation-test-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
$saved = $env:AI_GIT_GATEWAY
$env:AI_GIT_GATEWAY = '1'
function G { param([string]$Dir) & git -C $Dir @args 2>&1 | Out-Null }
function Run { param([string[]]$A) $o = & pwsh -NoProfile -File $script @A 2>&1; return @{ Code = $LASTEXITCODE; Json = ($o | Where-Object { "$_".StartsWith('{') } | Select-Object -Last 1 | ConvertFrom-Json); Raw = ($o -join ' ') } }

try {
    New-Item -ItemType Directory -Path $temp | Out-Null
    $bare = Join-Path $temp 'remote.git'
    $ws = Join-Path $temp 'ws'
    & git init --bare -b test-main $bare 2>&1 | Out-Null
    & git clone $bare $ws 2>&1 | Out-Null
    G $ws config user.email t@example.com; G $ws config user.name t
    G $ws checkout -b test-main
    Set-Content (Join-Path $ws 'a.txt') 'one'
    G $ws add -A; G $ws commit -m 'Pushed commit'; G $ws push -u origin test-main
    $pushed = "$(& git -C $ws rev-parse HEAD 2>&1)".Trim()
    Set-Content (Join-Path $ws 'b.txt') 'two'
    G $ws add -A; G $ws commit -m 'Local only commit'
    $local = "$(& git -C $ws rev-parse HEAD 2>&1)".Trim()

    $r = Run @('-Commit', $pushed, '-Repo', $ws, '-Base', 'origin/test-main')
    Assert 'pushed commit: exit 0' ($r.Code -eq 0) $r.Raw
    Assert 'pushed commit: ready' ($r.Json.ready -eq $true) $r.Raw

    $r = Run @('-Commit', $local, '-Repo', $ws, '-Base', 'origin/test-main')
    Assert 'local commit: exit 1' ($r.Code -eq 1) $r.Raw
    Assert 'local commit: not ready' ($r.Json.ready -eq $false) $r.Raw
    Assert 'local commit: hint has the push command' ($r.Json.hint -match 'push origin test-main') $r.Raw

    $r = Run @('-Commit', 'HEAD', '-Repo', $ws, '-Base', 'origin/test-main')
    Assert 'HEAD (unpushed): exit 1' ($r.Code -eq 1) $r.Raw

    $r = Run @('-Commit', 'deadbeefdeadbeef', '-Repo', $ws, '-Base', 'origin/test-main')
    Assert 'unknown commit: exit 2' ($r.Code -eq 2) $r.Raw

    $r = Run @('-Commit', $pushed, '-Repo', $ws, '-Base', 'origin/nope')
    Assert 'unknown base: exit 2' ($r.Code -eq 2) $r.Raw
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
