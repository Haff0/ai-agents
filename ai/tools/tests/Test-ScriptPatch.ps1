# Automated test of ai/tools/Invoke-ScriptPatch.ps1 and ai/tools/lib/ScriptPatch.ps1 (plan 082 Phase 11).
# Uses -AnswerFile only: no AI call, no network, no gateway. Writes only under the system temp directory.
# Run with: pwsh -NoProfile -File ai/tools/tests/Test-ScriptPatch.ps1
$ErrorActionPreference = 'Stop'
$tool = (Resolve-Path (Join-Path $PSScriptRoot '..\Invoke-ScriptPatch.ps1')).Path
. (Join-Path $PSScriptRoot '..\lib\ScriptPatch.ps1')
$fx = Join-Path $PSScriptRoot 'fixtures\script-patch'
$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('script-patch-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $tempRoot | Out-Null
$failures = 0
function Check([string]$Name, [bool]$Ok, $Detail = '') {
    if ($Ok) { Write-Host "PASS  $Name" }
    else { Write-Host "FAIL  $Name  $Detail"; $script:failures++ }
}

function New-TestRepo {
    param([string]$Name, [switch]$Crlf)
    $r = Join-Path $tempRoot $Name
    New-Item -ItemType Directory -Force -Path (Join-Path $r '.git'), (Join-Path $r 'src'), (Join-Path $r 'docs') | Out-Null
    $cs = "public class Calc {`n    public int Add(int a, int b) {`n        // TODO`n        return a + b;`n    }`n}`n"
    if ($Crlf) { $cs = $cs -replace "`n", "`r`n" }
    [IO.File]::WriteAllText((Join-Path $r 'src\Calc.cs'), $cs)
    [IO.File]::WriteAllText((Join-Path $r 'docs\readme.txt'), 'original')
    [IO.File]::WriteAllText((Join-Path $r 'old.txt'), 'to remove')
    return $r
}

function Invoke-Tool {
    param([string]$Repo, [string[]]$Answers, [string[]]$Extra = @(), [switch]$NoAllow)
    $a = @('-NoProfile', '-File', $tool, '-Worktree', $Repo, '-ArtifactsDir', (Join-Path $tempRoot ('art-' + [guid]::NewGuid().ToString('N').Substring(0, 6))))
    if (-not $NoAllow) { $a += '-AllowAnyWorktree' }
    if ($Answers) { $a += @('-AnswerFile', ((@($Answers | ForEach-Object { Join-Path $fx $_ })) -join ',')) }
    $a += $Extra
    $out = & pwsh @a 2>&1 | Out-String
    $line = ($out -split "\r?\n" | Where-Object { $_.StartsWith('{') } | Select-Object -Last 1)
    if (-not $line) { return [pscustomobject]@{ ok = $false; error = "no JSON: $out"; rounds = 0; edits = 0 } }
    return ($line | ConvertFrom-Json)
}
function Read-Text($p) { [IO.File]::ReadAllText($p) }

try {
    # 1. Valid script edits the right files.
    $r = New-TestRepo 'ok'
    $res = Invoke-Tool $r @('good.md')
    $cs = Read-Text (Join-Path $r 'src\Calc.cs')
    Check 'valid script: ok and 5 edits' ($res.ok -eq $true -and $res.edits -eq 5 -and $res.rounds -eq 1) ($res | ConvertTo-Json -Compress)
    Check 'valid script: Calc.cs edited twice' ($cs.Contains('return a + b + 1;') -and $cs.Contains("// done`n    // second line") -and -not $cs.Contains('TODO')) $cs
    Check 'valid script: new, set and remove applied' ((Read-Text (Join-Path $r 'src\New.txt')) -eq 'hello' -and (Read-Text (Join-Path $r 'docs\readme.txt')) -eq 'rewritten' -and -not (Test-Path (Join-Path $r 'old.txt')))
    Check 'valid script: patch file saved' ($res.patchFile -and (Test-Path $res.patchFile) -and $res.patchFile -like '*patch-01.ps1')

    # 2. Dry run writes nothing and prints the plan.
    $r = New-TestRepo 'dry'
    $res = Invoke-Tool $r @('good.md') @('-DryRun')
    Check 'dry run: ok, plan listed, nothing written' ($res.ok -eq $true -and @($res.plan).Count -eq 5 -and (Read-Text (Join-Path $r 'src\Calc.cs')).Contains('return a + b;') -and -not (Test-Path (Join-Path $r 'src\New.txt'))) ($res | ConvertTo-Json -Compress)

    # 3. Forbidden constructs are rejected before running (unit level, many shapes).
    $rootUnit = New-TestRepo 'unit'
    $bad = @(
        "Invoke-Expression 'x'",
        "& 'calc.exe'",
        ". 'x.ps1'",
        "[IO.File]::Delete('a')",
        "Edit-PatchFile -Path `$env:TEMP -Old 'a' -New 'b'",
        "`$x = 'a'",
        "Edit-PatchFile -Path (Get-Location) -Old 'a' -New 'b'",
        "Get-Content a.txt | Set-Content b.txt",
        "Remove-Item a.txt",
        "git push",
        "Invoke-WebRequest http://example.com",
        "Set-PatchFile -Path 'a.txt' -Content `"v `$(Get-Date)`"",
        "Set-PatchFile -Path 'a.txt' -Content 'x' > out.txt",
        "if (`$true) { Remove-PatchFile -Path 'a.txt' }",
        "Remove-PatchFile 'a.txt'",
        "Remove-PatchFile -Path 'a.txt' -Force",
        "Edit-PatchFile -Path 'a.txt' -Old '' -New 'b'",
        "Set-PatchFile -Path 'a.txt'",
        'Remove-PatchFile -Path ''a.txt'' ; Remove-PatchFile -Path ''b.txt'' && calc',
        "function Edit-PatchFile { }",
        "Set-Alias Edit-PatchFile Remove-Item",
        "Remove-PatchFile -Path 'x.txt' -ErrorAction Ignore",
        "Edit-PatchFile -Path 'a.txt' -Old 'a' -New ('b' + 'c')",
        "Edit-PatchFile @args",
        "Start-Process calc",
        "# only a comment"
    )
    $leaked = @()
    foreach ($b in $bad) {
        $c = Test-PatchScript -Script $b -Root $rootUnit
        if ($c.Ok) { $leaked += $b }
    }
    Check 'forbidden shapes all rejected' ($leaked.Count -eq 0) ($leaked -join ' || ')
    $good = Test-PatchScript -Script "Edit-PatchFile -Path 'src/Calc.cs' -Old 'a' -New 'b'`nRemove-PatchFile -Path:old.txt" -Root $rootUnit
    Check 'allowed shapes accepted (quoted, bare word, -Path:value)' ($good.Ok -and $good.Ops.Count -eq 2) ($good.Errors -join ';')

    # 3b. End to end: forbidden script is rejected and nothing runs.
    $r = New-TestRepo 'forbidden'
    $res = Invoke-Tool $r @('forbidden.md') @('-MaxFixRounds', '0')
    Check 'forbidden script: rejected before running' ($res.ok -eq $false -and $res.error -like '*rejected before running*' -and -not (Test-Path (Join-Path $r 'pwned.txt')) -and $res.edits -eq 0) ($res | ConvertTo-Json -Compress)

    # 4. Paths escaping the worktree are rejected.
    $r = New-TestRepo 'escape'
    $res = Invoke-Tool $r @('escape.md') @('-MaxFixRounds', '0')
    Check 'escaping path: rejected, outside file not created' ($res.ok -eq $false -and $res.error -like '*escapes the worktree*' -and -not (Test-Path (Join-Path $tempRoot 'outside.txt'))) ($res | ConvertTo-Json -Compress)
    $pathBad = @('../x', 'a/../../x', 'C:\Windows\x', '/etc/x', '\x', '.git/config', 'src/.GIT/hooks/x', '~/x', 'a:b', '')
    $leakedPaths = @($pathBad | Where-Object { try { [void](Resolve-PatchPath -Root $rootUnit -Path $_); $true } catch { $false } })
    Check 'path rules reject traversal, absolute and .git' ($leakedPaths.Count -eq 0) ($leakedPaths -join ' | ')
    Check 'path rules accept nested relative paths' ((Resolve-PatchPath -Root $rootUnit -Path 'src/a/../Calc.cs') -like '*src\Calc.cs')

    # 5. Edit-PatchFile mismatch: clear error, nothing written (even earlier ops of the script).
    $r = New-TestRepo 'nomatch'
    $res = Invoke-Tool $r @('nomatch.md') @('-MaxFixRounds', '0')
    Check 'no match: error names path and nearest line' ($res.ok -eq $false -and $res.error -like '*src/Calc.cs*not found*' -and $res.error -like '*return a + b;*') ($res | ConvertTo-Json -Compress)
    $r = New-TestRepo 'partial'
    $res = Invoke-Tool $r @('nomatch-partial.md') @('-MaxFixRounds', '0')
    Check 'failing script is all-or-nothing' ($res.ok -eq $false -and -not (Test-Path (Join-Path $r 'created.txt')) -and (Read-Text (Join-Path $r 'src\Calc.cs')).Contains('return a + b;'))
    $r = New-TestRepo 'ambiguous'
    $res = Invoke-Tool $r @('ambiguous.md') @('-MaxFixRounds', '0')
    Check 'ambiguous match: error says how many times' ($res.ok -eq $false -and $res.error -like '*occurs 3 times*') ($res | ConvertTo-Json -Compress)

    # 6. Fix rounds: the second answer repairs the first; without rounds the run fails.
    $r = New-TestRepo 'retry'
    $res = Invoke-Tool $r @('nomatch.md', 'fixed.md')
    Check 'fix round: second answer applied, rounds=2' ($res.ok -eq $true -and $res.rounds -eq 2 -and (Read-Text (Join-Path $r 'src\Calc.cs')).Contains('return b + a;')) ($res | ConvertTo-Json -Compress)
    $r = New-TestRepo 'noretry'
    $res = Invoke-Tool $r @('nomatch.md', 'fixed.md') @('-MaxFixRounds', '0')
    Check 'MaxFixRounds 0: single round, fails' ($res.ok -eq $false -and $res.rounds -eq 1 -and (Read-Text (Join-Path $r 'src\Calc.cs')).Contains('return a + b;'))

    # 7. Answer shape.
    $r = New-TestRepo 'shape'
    $res = Invoke-Tool $r @('twoblocks.md') @('-MaxFixRounds', '0')
    Check 'two code blocks rejected' ($res.ok -eq $false -and $res.error -like '*2 code blocks*')
    $res = Invoke-Tool $r @('noblock.md') @('-MaxFixRounds', '0')
    Check 'no code block rejected' ($res.ok -eq $false -and $res.error -match 'no .{3}powershell block')

    # 8. A directory outside <workspace>/worktree is refused without -AllowAnyWorktree.
    $r = New-TestRepo 'outside'
    $res = Invoke-Tool $r @('good.md') -NoAllow
    Check 'worktree outside workspace worktree dir refused' ($res.ok -eq $false -and $res.error -like '*task checkout*' -and (Read-Text (Join-Path $r 'docs\readme.txt')) -eq 'original') ($res | ConvertTo-Json -Compress)
    $plain = Join-Path $tempRoot 'plain'; New-Item -ItemType Directory -Force -Path $plain | Out-Null
    $res = Invoke-Tool $plain @('good.md')
    Check 'directory without .git refused' ($res.ok -eq $false -and $res.error -like '*not a git worktree*')

    # 9. CRLF file: an LF -Old still matches, line endings are kept.
    $r = New-TestRepo 'crlf' -Crlf
    $res = Invoke-Tool $r @('good.md')
    $cs = Read-Text (Join-Path $r 'src\Calc.cs')
    Check 'CRLF file: edits applied and CRLF kept' ($res.ok -eq $true -and $cs.Contains("// done`r`n    // second line") -and -not ($cs -match "[^\r]\n")) ($res | ConvertTo-Json -Compress)

    # 10. Prompt cap and line numbers.
    $r = New-TestRepo 'prompt'
    $big = (1..2000 | ForEach-Object { "line number $_ of a large file" }) -join "`n"
    [IO.File]::WriteAllText((Join-Path $r 'src\Big.txt'), $big)
    $p = Get-PatchPrompt -Task 'Do it' -Root $r -Files @('src/Calc.cs', 'src/Big.txt') -MaxContextChars 3000
    Check 'prompt: capped, numbered, has contract' ($p.Length -lt 3000 + 2500 -and $p -match '(?m)^\s+4\| ' -and $p.Contains('truncated at line') -and $p.Contains('exactly one ```powershell block') -and $p.Contains('TASK:'))
    $blocked = try { [void](Get-PatchPrompt -Task 't' -Root $r -Files @('../x.txt')); $false } catch { $true }
    Check 'prompt: file outside worktree refused' $blocked
}
finally {
    Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failures -gt 0) { Write-Host "`n$failures check(s) failed"; exit 1 }
Write-Host "`nAll checks passed"
