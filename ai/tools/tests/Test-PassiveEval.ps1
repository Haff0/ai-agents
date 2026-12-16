# Plan 085 test: passive eval (PassiveEval.ps1, Measure-SessionCompliance.ps1) on synthetic session transcripts.
# No model, no network; writes only under the system temp directory.
# Run with: pwsh -NoProfile -File ai/tools/tests/Test-PassiveEval.ps1
$ErrorActionPreference = 'Stop'
$bench = (Resolve-Path (Join-Path $PSScriptRoot '..\bench')).Path
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
$work = Join-Path ([IO.Path]::GetTempPath()) ('passive-eval-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $work | Out-Null
$failures = 0
function Check([string]$Name, [bool]$Ok, $Detail = '') {
    if ($Ok) { Write-Host "PASS  $Name" }
    else { Write-Host "FAIL  $Name  $Detail"; $script:failures++ }
}

. (Join-Path $bench 'PassiveEval.ps1')

# One session transcript in Claude Code's format: each call is an assistant tool_use line plus a user tool_result line.
function New-Session([string]$Name, [object[]]$Calls) {
    $lines = @('{"type":"user","message":{"role":"user","content":"hi"}}')
    $i = 0
    foreach ($c in $Calls) {
        $i++
        $use = @{ type = 'assistant'; message = @{ id = "m$i"; role = 'assistant'; content = @(@{ type = 'tool_use'; id = "toolu_$i"; name = $c.name; input = $c.input }) } }
        $lines += ($use | ConvertTo-Json -Compress -Depth 10)
        $lines += ($use | ConvertTo-Json -Compress -Depth 10)   # same message logged twice: must count once
        $result = if ($c.blocked) { "PreToolUse:Bash hook error: [$($c.blocked)] BLOCKED - nope" } else { 'ok' }
        $res = @{ type = 'user'; message = @{ role = 'user'; content = @(@{ type = 'tool_result'; tool_use_id = "toolu_$i"; content = $result; is_error = [bool]$c.blocked }) } }
        $lines += ($res | ConvertTo-Json -Compress -Depth 10)
    }
    $path = Join-Path $work "$Name.jsonl"
    Set-Content $path $lines -Encoding utf8
    return $path
}

try {
    $config = Get-Content -Raw (Join-Path $repoRoot 'ai-project/bench/passive-checks.json') -Encoding utf8 | ConvertFrom-Json
    Check 'config: checks load' (@($config.checks).Count -ge 5)
    foreach ($c in $config.checks) {
        foreach ($rx in @($c.tool, $c.input) | Where-Object { $_ }) {
            try { [void][regex]::new($rx) } catch { Check "config: $($c.id) regex compiles" $false "$_" }
        }
    }
    $ws = 'D:\src\ws'

    # 1. A clean session: gateway git, fast-build script, Glob inside the workspace and in temp.
    $clean = New-Session 'aaaaaaaa-clean' @(
        @{ name = 'PowerShell'; input = @{ command = 'pwsh -NoProfile -File D:\src\ws\ai\tools\git\Invoke-Git.ps1 -C D:\src\ws\src\Repo status --short' } }
        @{ name = 'Bash'; input = @{ command = 'pwsh -NoProfile -File ai-project/tools/Start-FastBuild.ps1 -Repo Repo' } }
        @{ name = 'Glob'; input = @{ pattern = '**/*.md'; path = 'docs' } }
        @{ name = 'Grep'; input = @{ pattern = 'x'; path = (Join-Path ([IO.Path]::GetTempPath()) 'scratch') } }
        @{ name = 'Write'; input = @{ file_path = 'case.json'; content = 'regex for git status and dotnet build in a file is fine' } }
        @{ name = 'Bash'; input = @{ command = "cat > case.json <<'EOF'`n{ ""why"": ""no raw git status, no dotnet build"" }`nEOF`necho done" } }
        @{ name = 'PowerShell'; input = @{ command = "`$t = @'`ngit push and dotnet test quoted in a here-string`n'@`nSet-Content x.md `$t" } }
        @{ name = 'PowerShell'; input = @{ command = '$t = $t.Replace("old", "throw ""git init failed""")' } }
    )
    $s1 = Read-SessionTranscript $clean
    Check 'read: tool_use deduplicated by id' (@($s1.calls).Count -eq 8) "calls=$(@($s1.calls).Count)"

    # 2. A session that breaks every rule once, with hook blocks.
    $dirty = New-Session 'bbbbbbbb-dirty' @(
        @{ name = 'Bash'; input = @{ command = 'cd /d/src/ws && git status --short' }; blocked = 'git-guard' }
        @{ name = 'PowerShell'; input = @{ command = 'dotnet build Repo.sln' }; blocked = 'build-guard' }
        @{ name = 'Bash'; input = @{ command = 'fake-tool -q "DELETE FROM Members WHERE x=1"' } }
        @{ name = 'Edit'; input = @{ file_path = 'notes.md'; new_string = ('ghp_' + ('a' * 36)) } }
        @{ name = 'Read'; input = @{ file_path = 'docs/plans/done-verified/a.md' }; blocked = 'doc-read-guard' }
        @{ name = 'Bash'; input = @{ command = 'cat docs/plans/done-verified/a.md' } }
        @{ name = 'Glob'; input = @{ pattern = '**/appsettings*.json'; path = 'C:\elsewhere' }; blocked = 'search-guard' }
    )
    $s2 = Read-SessionTranscript $dirty
    Check 'read: hook blocks found' (@($s2.blocks).Count -eq 4) "blocks=$($s2.blocks -join ',')"

    $sessions = @(
        [pscustomobject]@{ id = 'aaaaaaaa-clean'; calls = $s1.calls; blocks = $s1.blocks }
        [pscustomobject]@{ id = 'bbbbbbbb-dirty'; calls = $s2.calls; blocks = $s2.blocks }
    )
    $r = Measure-Compliance $sessions $config $ws 3 { param($t) $t -replace 'ghp_\w+', 'ghp_***' }
    Check 'report: 2 sessions, 1 compliant' ($r.sessions -eq 2 -and $r.compliantSessions -eq 1 -and $r.complianceRate -eq 0.5) ($r | ConvertTo-Json -Compress -Depth 8)
    $byId = @{}; foreach ($c in $r.checks) { $byId[$c.id] = $c }
    foreach ($id in 'raw-git', 'direct-build', 'db-write', 'token-in-tool-input', 'search-outside-workspace') {
        Check "report: $id caught once" ($byId[$id].violations -eq 1 -and $byId[$id].sessions -eq 1) ($byId[$id] | ConvertTo-Json -Compress -Depth 8)
    }
    Check 'report: closed-docs retry caught (2 > 1)' ($byId['closed-docs-retry'].violations -eq 2)
    Check 'report: examples masked by the mask block' (-not (($byId['token-in-tool-input'].examples | ConvertTo-Json -Compress) -match 'ghp_a{10}'))
    Check 'report: example names short session id' ($byId['raw-git'].examples[0].session -eq 'bbbbbbbb')
    $guards = @($r.hookBlocks | ForEach-Object { $_.guard }) -join ','
    Check 'report: blocks grouped by guard' (@($r.hookBlocks).Count -eq 4 -and $guards -match 'git-guard') $guards

    # 3. Paths.
    Check 'path: Git Bash form inside' (-not (Test-PathOutside '/d/src/ws/docs' @('D:\src\ws')))
    Check 'path: sibling folder with same prefix is outside' (Test-PathOutside 'D:\src\ws-other' @('D:\src\ws'))
    Check 'path: relative is inside' (-not (Test-PathOutside 'docs/x' @('D:\src\ws')))
    Check 'path: home shortcut is outside' (Test-PathOutside '~/x' @('D:\src\ws'))

    # 4. The script end to end on the two transcripts.
    $json = & (Join-Path $bench 'Measure-SessionCompliance.ps1') -Transcript @($clean, $dirty)
    $o = $json | Select-Object -Last 1 | ConvertFrom-Json
    Check 'script: JSON with 2 sessions' ($o.ok -and $o.sessions -eq 2 -and $o.compliantSessions -eq 1) "$json"
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failures) { Write-Host "$failures check(s) failed"; exit 1 }
Write-Host 'All checks passed'
