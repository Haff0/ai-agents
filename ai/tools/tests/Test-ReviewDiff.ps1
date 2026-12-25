# Tests of ai/tools/Get-ReviewDiff.ps1 and lib/LeakScan.ps1 on a throwaway repo.
# Run: pwsh -NoProfile -File ai/tools/tests/Test-ReviewDiff.ps1
$ErrorActionPreference = 'Stop'
$tools = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
. (Join-Path $tools 'lib/LeakScan.ps1')

$script:passed = 0
$script:failed = [Collections.Generic.List[string]]::new()
function Assert([string]$Name, [bool]$Condition) { if ($Condition) { $script:passed++ } else { $script:failed.Add($Name) } }

$temp = Join-Path ([IO.Path]::GetTempPath()) ("review-diff-test-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
$saved = $env:AI_GIT_GATEWAY
$env:AI_GIT_GATEWAY = '1'
function G { & git -C $temp @args 2>&1 | Out-Null }
function Get-Diff { (& pwsh -NoProfile -File (Join-Path $tools 'Get-ReviewDiff.ps1') -Repo $temp -Base base -OutFile (Join-Path $temp '.git/out.patch')) | ConvertFrom-Json }

try {
    New-Item -ItemType Directory -Path $temp | Out-Null
    G init -b work; G config user.email t@example.com; G config user.name t
    Set-Content (Join-Path $temp 'a.txt') 'one'; G add -A; G commit -m 'Initial'; G branch base

    Set-Content (Join-Path $temp 'committed.txt') 'c'; G add -A; G commit -m 'Second'
    Set-Content (Join-Path $temp 'staged.txt') 's'; G add staged.txt
    Set-Content (Join-Path $temp 'a.txt') 'two'
    Set-Content (Join-Path $temp 'new.txt') 'n'
    $r = Get-Diff
    foreach ($f in 'committed.txt', 'staged.txt', 'a.txt', 'new.txt') { Assert "sees $f" ($r.files -contains $f) }
    Assert 'low risk' (@($r.highRisk).Count -eq 0)

    G add -A; G commit -m 'Third'
    Assert 'fingerprint survives a commit' ((Get-Diff).fingerprint -eq $r.fingerprint)
    Set-Content (Join-Path $temp 'a.txt') 'three'
    Assert 'fingerprint changes with content' ((Get-Diff).fingerprint -ne $r.fingerprint)

    New-Item -ItemType Directory -Path (Join-Path $temp 'secrets') | Out-Null
    Set-Content (Join-Path $temp 'secrets/db.uat.json') 'hidden-value'
    $r = Get-Diff
    if (-not $r.ok) { $script:failed.Add("Get-ReviewDiff: $($r.error)") }
    Assert 'secrets folder reported' (@(@($r.secrets) -match 'secrets/db\.uat\.json').Count -gt 0)
    Assert 'secret content not exported' (-not ((Get-Content (Join-Path $temp '.git/out.patch') -Raw) -match 'hidden-value'))

    $fake = 'AKIA' + ('A' * 16)
    $found = @(Find-SecretLines @('+++ b/x.cs', "+var k = `"$fake`";"))
    Assert 'key in an added line' ($found.Count -eq 1 -and $found[0] -notmatch $fake)
    Assert 'example env is allowed' (-not (Find-SecretPaths @('.env.example')))

    Set-Content (Join-Path $temp 'PaymentService.cs') 'class P {}'
    Assert 'payment path is high risk' (@((Get-Diff).highRisk) -contains 'sensitive path')
}
finally {
    $env:AI_GIT_GATEWAY = $saved
    Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
}

"passed=$script:passed failed=$($script:failed.Count)"
$script:failed
if ($script:failed.Count -gt 0) { exit 1 }
