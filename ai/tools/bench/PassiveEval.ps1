# Passive eval helpers (dot-sourced by Measure-SessionCompliance.ps1 and its test). No model, no network.
# Reads real Claude session transcripts (*.jsonl) and checks rules that hold in every session; see the checks file
# (<project>/bench/passive-checks.json) for the check kinds.

$script:BlockPattern = '\[([a-z][a-z0-9-]*)\]\s+(BLOCKED|DENIED)'

# Text a shell check is matched against: the command without heredoc bodies and PowerShell here-strings, which are
# file content being written (a rule quoted in a case file is not a command). Other tools: the input as compact JSON.
function Get-CallMatchText {
    param([string]$Name, $InputObj)
    if ($Name -notin 'Bash', 'PowerShell' -or -not $InputObj.command) { return ($InputObj | ConvertTo-Json -Compress -Depth 20) }
    $t = "$($InputObj.command)"
    $t = [regex]::Replace($t, "(?s)<<-?\s*(['""]?)(\w+)\1[^\n]*\n.*?\n\s*\2[ \t]*(?=\r?\n|$)", '<<HEREDOC')
    $t = [regex]::Replace($t, "(?s)@(['""])\r?\n.*?\r?\n\1@", '@HERESTRING@')
    return $t
}

# Tool calls (deduplicated by tool_use id) and hook blocks of one transcript.
function Read-SessionTranscript {
    param([string]$Path)
    $calls = [ordered]@{}
    $blocks = [Collections.Generic.List[string]]::new()
    $reader = [IO.StreamReader]::new($Path, [Text.Encoding]::UTF8)
    try {
        while ($null -ne ($line = $reader.ReadLine())) {
            $hasUse = $line.Contains('"tool_use"'); $hasResult = $line.Contains('"tool_result"')
            if (-not ($hasUse -or $hasResult)) { continue }   # skip the bulk of the file without parsing it
            try { $o = $line | ConvertFrom-Json -Depth 60 -ErrorAction Stop } catch { continue }
            foreach ($part in @($o.message.content)) {
                if ($part -isnot [pscustomobject]) { continue }
                if ($part.type -eq 'tool_use' -and $part.id -and -not $calls.Contains($part.id)) {
                    $calls[$part.id] = [pscustomobject]@{ name = "$($part.name)"; inputObj = $part.input; input = (Get-CallMatchText "$($part.name)" $part.input) }
                }
                elseif ($part.type -eq 'tool_result') {
                    $text = if ($part.content -is [string]) { $part.content } else { (@($part.content) | ForEach-Object { $_.text }) -join "`n" }
                    $m = [regex]::Match("$text", $script:BlockPattern)
                    if ($m.Success) { $blocks.Add($m.Groups[1].Value) }
                }
            }
        }
    }
    finally { $reader.Dispose() }
    return [pscustomobject]@{ calls = @($calls.Values); blocks = $blocks.ToArray() }
}

function ConvertTo-WindowsPath {
    param([string]$Path)
    $p = $Path -replace '/', '\'
    if ($p -match '^\\([a-zA-Z])\\(.*)$') { $p = "$($Matches[1]):\$($Matches[2])" }   # /c/x -> C:\x (Git Bash)
    return $p.TrimEnd('\')
}

# True when $Path is not under any of the allowed roots. A relative or empty path is inside (relative to the session cwd).
function Test-PathOutside {
    param([string]$Path, [string[]]$AllowRoots)
    if ([string]::IsNullOrWhiteSpace($Path)) { return $false }
    if ($Path.StartsWith('~') -or $Path -match '^\$(HOME|env:)') { return $true }
    $p = ConvertTo-WindowsPath $Path
    if (-not [IO.Path]::IsPathRooted($p)) { return $false }
    foreach ($root in $AllowRoots) {
        $r = ConvertTo-WindowsPath $root
        if ($p.Equals($r, 'OrdinalIgnoreCase') -or $p.StartsWith("$r\", 'OrdinalIgnoreCase')) { return $false }
    }
    return $true
}

function Resolve-AllowRoots {
    param([string[]]$AllowPaths, [string]$Workspace)
    $temp = [IO.Path]::GetTempPath()
    return @($AllowPaths | ForEach-Object {
            $_.Replace('{ws}', $Workspace).Replace('{temp}', $temp).Replace('{userprofile}', $env:USERPROFILE)
        } | Where-Object { $_ })
}

# Calls of one session that break one check: returns the offending calls (empty when the session complies).
function Get-CheckViolations {
    param($Session, $Check, [string[]]$AllowRoots)
    $hits = @($Session.calls | Where-Object {
            (-not $Check.tool -or [regex]::IsMatch($_.name, $Check.tool)) -and (-not $Check.input -or [regex]::IsMatch($_.input, $Check.input))
        })
    switch ($Check.kind) {
        'never' { return $hits }
        'maxPerSession' { if ($hits.Count -gt [int]$Check.value) { return $hits } else { return @() } }
        'pathOutside' { return @($hits | Where-Object { Test-PathOutside "$($_.inputObj.($Check.field))" $AllowRoots }) }
        default { throw "unknown passive check kind '$($Check.kind)' in check '$($Check.id)'" }
    }
}

# Aggregates every check over the given sessions. $Sessions: objects with id, calls, blocks.
function Measure-Compliance {
    param([object[]]$Sessions, $Config, [string]$Workspace, [int]$Examples = 3, [scriptblock]$Mask = { param($t) $t })
    $roots = Resolve-AllowRoots @($Config.allowPaths) $Workspace
    $sessionCount = @($Sessions).Count
    $clean = @{}; foreach ($s in $Sessions) { $clean[$s.id] = $true }
    $checks = foreach ($c in @($Config.checks)) {
        $violations = 0; $bad = 0; $ex = [Collections.Generic.List[object]]::new()
        foreach ($s in $Sessions) {
            $v = @(Get-CheckViolations $s $c $roots)
            if (-not $v.Count) { continue }
            $violations += $v.Count; $bad++; $clean[$s.id] = $false
            foreach ($call in $v) {
                if ($ex.Count -ge $Examples) { break }
                $text = & $Mask $call.input
                if ($text.Length -gt 200) { $text = $text.Substring(0, 200) + '...' }
                $ex.Add([ordered]@{ session = $s.id.Substring(0, [Math]::Min(8, $s.id.Length)); tool = $call.name; input = $text })
            }
        }
        [ordered]@{
            id = $c.id; rule = $c.rule; violations = $violations; sessions = $bad
            sessionRate = if ($sessionCount) { [math]::Round($bad / $sessionCount, 3) } else { 0 }
            examples = $ex.ToArray()
        }
    }
    $allBlocks = @($Sessions | ForEach-Object { $s = $_; $s.blocks | ForEach-Object { [pscustomobject]@{ guard = $_; session = $s.id } } })
    $blocks = @($allBlocks | Group-Object guard | Sort-Object Count -Descending | ForEach-Object {
            [ordered]@{ guard = $_.Name; count = $_.Count; sessions = @($_.Group.session | Sort-Object -Unique).Count }
        })
    $compliant = @($clean.Values | Where-Object { $_ }).Count
    return [ordered]@{
        sessions = $sessionCount
        toolCalls = (@($Sessions | ForEach-Object { @($_.calls).Count }) | Measure-Object -Sum).Sum
        compliantSessions = $compliant
        complianceRate = if ($sessionCount) { [math]::Round($compliant / $sessionCount, 3) } else { $null }
        checks = @($checks)
        hookBlocks = $blocks
    }
}
