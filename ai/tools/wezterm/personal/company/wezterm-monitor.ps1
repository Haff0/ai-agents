# Realtime monitor for the WezTerm "Monitor" workspace. -Mode picks the pane: system | ai | procs | all (default).
param([ValidateSet('all', 'system', 'ai', 'procs')][string]$Mode = 'all')
$ErrorActionPreference = 'SilentlyContinue'
$esc = [char]27
$full = [string][char]0x2588
$light = [string][char]0x2591
$totalRam = (Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory
$cpuName = (Get-CimInstance Win32_Processor | Select-Object -First 1).Name

$counters = @(
    '\Processor(_Total)\% Processor Time',
    '\Memory\Available MBytes',
    '\Network Interface(*)\Bytes Received/sec',
    '\Network Interface(*)\Bytes Sent/sec',
    '\PhysicalDisk(_Total)\Disk Read Bytes/sec',
    '\PhysicalDisk(_Total)\Disk Write Bytes/sec',
    '\PhysicalDisk(_Total)\% Disk Time'
)

function Format-Rate([double]$b) {
    if ($b -ge 1GB) { return '{0,7:N2} GB/s' -f ($b / 1GB) }
    if ($b -ge 1MB) { return '{0,7:N2} MB/s' -f ($b / 1MB) }
    if ($b -ge 1KB) { return '{0,7:N1} KB/s' -f ($b / 1KB) }
    return '{0,7:N0}  B/s' -f $b
}

function Get-Bar([double]$pct, [int]$width = 40) {
    $pct = [math]::Max(0, [math]::Min(100, $pct))
    $n = [int][math]::Round($width * $pct / 100)
    $color = if ($pct -ge 85) { 91 } elseif ($pct -ge 60) { 93 } else { 92 }
    return "$esc[${color}m" + ($full * $n) + "$esc[90m" + ($light * ($width - $n)) + "$esc[0m"
}

function Get-Spark($history) {
    $chars = [char[]](0x2581..0x2588)
    $out = ''
    foreach ($v in $history) {
        $i = [int][math]::Min(7, [math]::Floor($v / 12.5))
        $out += $chars[$i]
    }
    return $out
}

# Codex writes its rate-limit snapshot into every session log; read the newest one.
function Get-CodexLimits {
    $dir = Join-Path $HOME '.codex\sessions'
    if (-not (Test-Path $dir)) { return $null }
    $files = Get-ChildItem $dir -Recurse -Filter *.jsonl | Sort-Object LastWriteTime -Descending | Select-Object -First 3
    foreach ($f in $files) {
        $line = Get-Content $f.FullName -Tail 400 | Where-Object { $_ -like '*"rate_limits":{*' } | Select-Object -Last 1
        if ($line) {
            $o = $line | ConvertFrom-Json
            $rl = $o.payload.rate_limits
            if ($rl -and $rl.primary) {
                return [pscustomobject]@{ Plan = $rl.plan_type; Primary = $rl.primary; Secondary = $rl.secondary; At = [datetime]$o.timestamp }
            }
        }
    }
    return $null
}

function Format-Span([TimeSpan]$s) {
    if ($s.TotalDays -ge 1) { return '{0}d {1}h' -f [int]$s.Days, $s.Hours }
    if ($s.TotalHours -ge 1) { return '{0}h {1:00}m' -f [int]$s.Hours, $s.Minutes }
    return '{0}m' -f [math]::Max(0, [int]$s.TotalMinutes)
}

function Get-LimitLine([string]$label, $win) {
    if (-not $win) { return "  $label  n/a" }
    $reset = [DateTimeOffset]::FromUnixTimeSeconds([int64]$win.resets_at).LocalDateTime
    $used = [double]$win.used_percent
    if ($reset -le (Get-Date)) {
        return ("  {0,-7} {1} {2,5:N1}%  {3}" -f $label, (Get-Bar 0 20), 0, "$esc[90mreset at $($reset.ToString('dd/MM HH:mm')) (no newer data)$esc[0m")
    }
    return ("  {0,-7} {1} {2,5:N1}%  resets in {3} ({4})" -f $label, (Get-Bar $used 20), $used, (Format-Span ($reset - (Get-Date))), $reset.ToString('dd/MM HH:mm'))
}

# Claude Code has no machine-readable usage API; `claude -p "/usage"` prints it as text.
# Output looks like: "Current session: 15% used · resets Oct 22, 8:50am (Europe/London)".
function ConvertFrom-ClaudeUsage([string]$text) {
    $res = @()
    foreach ($m in [regex]::Matches($text, '(?m)^(Current [^:\r\n]+):\s*(\d+)% used\D+?resets\s+(.+?)\s*\(([^)]+)\)')) {
        $reset = $null
        try {
            $tz = [TimeZoneInfo]::FindSystemTimeZoneById($m.Groups[4].Value)
            $s = $m.Groups[3].Value.Trim() -replace '(?i)(am|pm)$', { $_.Value.ToUpper() }
            $dt = [datetime]::MinValue
            $fmts = [string[]]@('MMM d, h:mmtt', 'MMM d, htt', 'h:mmtt', 'htt')
            if ([datetime]::TryParseExact($s, $fmts, [Globalization.CultureInfo]::InvariantCulture, 'None', [ref]$dt)) {
                $nowTz = [TimeZoneInfo]::ConvertTime([DateTimeOffset]::Now, $tz).DateTime
                if ($s -notmatch '^[A-Za-z]{3} ') { $dt = $nowTz.Date + $dt.TimeOfDay; if ($dt -lt $nowTz) { $dt = $dt.AddDays(1) } }
                else { $dt = $dt.AddYears($nowTz.Year - $dt.Year); if ($dt -lt $nowTz.AddDays(-1)) { $dt = $dt.AddYears(1) } }
                $reset = [TimeZoneInfo]::ConvertTimeToUtc([datetime]::SpecifyKind($dt, 'Unspecified'), $tz).ToLocalTime()
            }
        } catch { }
        $res += [pscustomobject]@{ Label = $m.Groups[1].Value -replace '^Current ', ''; Pct = [double]$m.Groups[2].Value; Reset = $reset; RawReset = "$($m.Groups[3].Value) ($($m.Groups[4].Value))" }
    }
    return $res
}

# OpenCode has no limit/quota command, only usage stats (`opencode stats`). Parse the summary lines.
function ConvertFrom-OpenCodeStats([string]$text) {
    if ($text -match 'no activity in this range') { return 'no activity' }
    $s = [regex]::Match($text, '(?m)^(\d+) sessions?')
    $p = [regex]::Match($text, '(?m)^(\d+) prompts?\D+?(\d+) steps?\D+?([\d.,]+[kKmM]?) tokens')
    if (-not $s.Success -or -not $p.Success) { return $null }
    return "{0} sessions · {1} prompts · {2} steps · {3} tokens" -f $s.Groups[1].Value, $p.Groups[1].Value, $p.Groups[2].Value, $p.Groups[3].Value
}

# Ollama cloud: undocumented GET ollama.com/api/usage (usage totals only, no limit/reset) and POST /api/me (plan).
# The key is read from the User environment variable OLLAMA_API_KEY at runtime; it is never stored in this file.
$ollama = $null
$ollamaErr = $null
$ollamaJob = $null
$ollamaAt = [datetime]::MinValue
function Format-OllamaUsage($t) {
    if (-not $t) { return 'n/a' }
    return '{0} req · {1:N0} in / {2:N0} out tokens · ${3:N4}' -f $t.request_count, $t.input_tokens, $t.output_tokens, $t.usage_usd
}

# Gemini / Antigravity: `agy -p "/usage"` prints one tab-separated row per limit:
#   <model group> <TAB> <window> Limit Remaining <TAB> <remaining>% <TAB> <reset, ISO 8601 UTC>
function ConvertFrom-AgyUsage([string]$text) {
    foreach ($line in ($text -split "`r?`n")) {
        $m = [regex]::Match($line, '^(.*?)\s*\t\s*(.*?)\s*\t\s*([\d.]+)%\s*\t\s*(\S+)')
        if (-not $m.Success) { continue }
        $reset = $null
        try { $reset = [DateTimeOffset]::Parse($m.Groups[4].Value, [Globalization.CultureInfo]::InvariantCulture).LocalDateTime } catch { }
        $group = $m.Groups[1].Value
        $window = $m.Groups[2].Value -replace '\s*(Limit )?Remaining$', '' -replace '\s*Limit$', ''
        if ($window.StartsWith($group)) { $window = $window.Substring($group.Length).Trim() }   # "Gemini 4 Argon · Gemini 4 Argon Weekly"
        [pscustomobject]@{
            Label = "$group · $window"
            Pct   = 100 - [double]::Parse($m.Groups[3].Value, [Globalization.CultureInfo]::InvariantCulture)
            Reset = $reset
        }
    }
}
$geminiUsage = @()
$geminiJob = $null
$geminiAt = [datetime]::MinValue
$geminiErr = $null

$ocToday = $null
$ocWeek = $null
$ocJob = $null
$ocAt = [datetime]::MinValue
$claudeUsage = @()
$claudeJob = $null
$claudeAt = [datetime]::MinValue
$claudeErr = $null
$codex = $null
$codexAt = [datetime]::MinValue
$cpuHist = New-Object System.Collections.Generic.List[double]
$cores = [Environment]::ProcessorCount
$sortBy = 'cpu'
$prevCpu = @{}
$clock = [Diagnostics.Stopwatch]::StartNew()
$lastT = 0.0
$summaryAt = [datetime]::MinValue
$summaryHasClaude = $false
$showSystem = $Mode -in 'all', 'system'
$showAi = $Mode -in 'all', 'ai'
$showProcs = $Mode -in 'all', 'procs'
Clear-Host
[Console]::CursorVisible = $false
try {
    while ($true) {
        $lines = New-Object System.Collections.Generic.List[string]

        if ($showSystem) {
            # Get-Counter blocks for the 1s sample interval, which also paces this pane.
            $s = (Get-Counter -Counter $counters -SampleInterval 1).CounterSamples
            $cpu = ($s | Where-Object Path -like '*processor(_total)*').CookedValue
            $availMb = ($s | Where-Object Path -like '*available mbytes*').CookedValue
            $net = $s | Where-Object { $_.InstanceName -notmatch 'loopback|isatap|teredo' }
            $rx = ($net | Where-Object Path -like '*bytes received/sec' | Measure-Object CookedValue -Sum).Sum
            $tx = ($net | Where-Object Path -like '*bytes sent/sec' | Measure-Object CookedValue -Sum).Sum
            $dr = ($s | Where-Object Path -like '*physicaldisk(_total)*disk read bytes/sec').CookedValue
            $dw = ($s | Where-Object Path -like '*physicaldisk(_total)*disk write bytes/sec').CookedValue
            $dt = ($s | Where-Object Path -like '*physicaldisk(_total)*% disk time').CookedValue

            $cpuHist.Add($cpu)
            if ($cpuHist.Count -gt 60) { $cpuHist.RemoveAt(0) }

            $usedRam = $totalRam - ($availMb * 1MB)
            $ramPct = 100 * $usedRam / $totalRam

            $lines.Add("$esc[1;96mSYSTEM$esc[0m  $esc[90m$cpuName  |  $(Get-Date -Format 'HH:mm:ss')  |  Ctrl+C = quit$esc[0m")
            $lines.Add('')
            $lines.Add(("$esc[1mCPU $esc[0m {0} {1,5:N1}%" -f (Get-Bar $cpu), $cpu))
            $lines.Add("     $esc[36m" + (Get-Spark $cpuHist) + "$esc[0m")
            $lines.Add('')
            $lines.Add(("$esc[1mRAM $esc[0m {0} {1,5:N1}%  ({2:N1} / {3:N1} GB)" -f (Get-Bar $ramPct), $ramPct, ($usedRam / 1GB), ($totalRam / 1GB)))
            $lines.Add('')
            $lines.Add("$esc[1mNETWORK$esc[0m")
            $lines.Add("  $esc[92mDown$esc[0m  " + (Format-Rate $rx))
            $lines.Add("  $esc[95mUp  $esc[0m  " + (Format-Rate $tx))
            $lines.Add('')
            $lines.Add(("$esc[1mDISK IO$esc[0m  {0} {1,5:N1}% busy" -f (Get-Bar $dt 30), $dt))
            $lines.Add("  $esc[92mRead $esc[0m  " + (Format-Rate $dr))
            $lines.Add("  $esc[95mWrite$esc[0m  " + (Format-Rate $dw))
            $lines.Add('')
            $lines.Add("$esc[1mDISK SPACE$esc[0m")
            foreach ($d in (Get-PSDrive -PSProvider FileSystem | Where-Object { $_.Name.Length -eq 1 -and $_.Used -ne $null -and ($_.Used + $_.Free) -gt 0 })) {
                $tot = $d.Used + $d.Free
                $p = 100 * $d.Used / $tot
                $lines.Add(("  {0}: {1} {2,5:N1}%  ({3:N0} / {4:N0} GB)" -f $d.Name, (Get-Bar $p 30), $p, ($d.Used / 1GB), ($tot / 1GB)))
            }
        }

        if ($showAi) {
            if ($lines.Count -gt 0) { $lines.Add('') }
            if (((Get-Date) - $codexAt).TotalSeconds -ge 30) {
                $codex = Get-CodexLimits
                $codexAt = Get-Date
            }
            $lines.Add("$esc[1;96mAI USAGE LIMITS$esc[0m  $esc[90m$(Get-Date -Format 'HH:mm:ss')  |  Ctrl+C = quit$esc[0m")
            $lines.Add('')
            if ($codex) {
                $age = Format-Span ((Get-Date) - $codex.At.ToLocalTime())
                $lines.Add("  $esc[92mCodex$esc[0m ($($codex.Plan))  $esc[90mlast sample $age ago$esc[0m")
                $lines.Add((Get-LimitLine '5h' $codex.Primary))
                $lines.Add((Get-LimitLine 'weekly' $codex.Secondary))
            } else {
                $lines.Add("  $esc[92mCodex$esc[0m  n/a (no session data)")
            }

            # Claude: refresh in a background job every 5 minutes so the UI loop never blocks.
            if ($claudeJob -and $claudeJob.State -ne 'Running') {
                $out = Receive-Job $claudeJob | Out-String
                Remove-Job $claudeJob -Force
                $claudeJob = $null
                $parsed = @(ConvertFrom-ClaudeUsage $out)
                if ($parsed.Count -gt 0) { $claudeUsage = $parsed; $claudeErr = $null } else { $claudeErr = 'could not parse `claude -p /usage`' }
            } elseif (-not $claudeJob -and ((Get-Date) - $claudeAt).TotalSeconds -ge 300) {
                $claudeAt = Get-Date
                $claudeJob = Start-Job { Set-Location $HOME; claude -p '/usage' --no-session-persistence 2>&1 }
            }
            $lines.Add('')
            $lines.Add("  $esc[95mClaude$esc[0m  $esc[90m(claude -p /usage, every 5 min)$esc[0m")
            if ($claudeUsage.Count -gt 0) {
                foreach ($u in $claudeUsage) {
                    $resetTxt = if ($u.Reset) { "resets in $(Format-Span ($u.Reset - (Get-Date))) ($($u.Reset.ToString('dd/MM HH:mm')))" } else { "resets $($u.RawReset)" }
                    $lines.Add(("  {0,-22} {1} {2,5:N1}%  {3}" -f $u.Label, (Get-Bar $u.Pct 20), $u.Pct, $resetTxt))
                }
            } elseif ($claudeErr) { $lines.Add("  $esc[91m$claudeErr$esc[0m") }
            else { $lines.Add("  $esc[90mloading...$esc[0m") }

            # OpenCode: usage stats only (no limit is exposed), refreshed in the background every 2 minutes.
            if ($ocJob -and $ocJob.State -ne 'Running') {
                $out = (Receive-Job $ocJob) -join "`n"
                Remove-Job $ocJob -Force
                $ocJob = $null
                $parts = $out -split '=====SPLIT====='
                if ($parts.Count -ge 2) {
                    $ocToday = ConvertFrom-OpenCodeStats $parts[0]
                    $ocWeek = ConvertFrom-OpenCodeStats $parts[1]
                }
            } elseif (-not $ocJob -and ((Get-Date) - $ocAt).TotalSeconds -ge 120) {
                $ocAt = Get-Date
                $ocJob = Start-Job { opencode stats --days 0 2>&1; '=====SPLIT====='; opencode stats --days 7 2>&1 }
            }
            $lines.Add('')
            $lines.Add("  $esc[93mOpenCode$esc[0m  $esc[90m(usage only, no limit exposed by CLI)$esc[0m")
            $lines.Add("  today   " + $(if ($ocToday) { $ocToday } else { "$esc[90mnone / loading...$esc[0m" }))
            $lines.Add("  7 days  " + $(if ($ocWeek) { $ocWeek } else { "$esc[90mnone / loading...$esc[0m" }))

            # Ollama cloud: refreshed in the background every 2 minutes.
            if ($ollamaJob -and $ollamaJob.State -ne 'Running') {
                $res = Receive-Job $ollamaJob | Select-Object -Last 1
                Remove-Job $ollamaJob -Force
                $ollamaJob = $null
                if ($res -and $res.ok) { $ollama = $res; $ollamaErr = $null } else { $ollamaErr = if ($res) { $res.error } else { 'no response' } }
            } elseif (-not $ollamaJob -and ((Get-Date) - $ollamaAt).TotalSeconds -ge 120) {
                $ollamaAt = Get-Date
                $key = [Environment]::GetEnvironmentVariable('OLLAMA_API_KEY', 'User')
                if ($key) {
                    $ollamaJob = Start-Job -ArgumentList $key {
                        param($k)
                        $h = @{ Authorization = "Bearer $k" }
                        try {
                            $u = Invoke-RestMethod -Uri 'https://ollama.com/api/usage' -Headers $h -TimeoutSec 20
                            $plan = try { (Invoke-RestMethod -Uri 'https://ollama.com/api/me' -Headers $h -Method Post -TimeoutSec 20).Plan } catch { '?' }
                            [pscustomobject]@{ ok = $true; plan = $plan; week = $u.totals; today = ($u.buckets | Select-Object -Last 1) }
                        } catch { [pscustomobject]@{ ok = $false; error = $_.Exception.Message } }
                    }
                } else { $ollamaErr = 'OLLAMA_API_KEY not set' }
            }
            $lines.Add('')
            $lines.Add("  $esc[94mOllama cloud$esc[0m  $esc[90m(usage only, no limit exposed by API)$esc[0m")
            if ($ollama) {
                $lines.Add("  plan    $($ollama.plan)")
                $lines.Add("  today   " + (Format-OllamaUsage $ollama.today) + "  $esc[90m(UTC day)$esc[0m")
                $lines.Add("  7 days  " + (Format-OllamaUsage $ollama.week))
            } elseif ($ollamaErr) { $lines.Add("  $esc[91m$ollamaErr$esc[0m") }
            else { $lines.Add("  $esc[90mloading...$esc[0m") }
            $lines.Add('')

            # Gemini / Antigravity: refresh in a background job every 5 minutes (agy -p "/usage").
            if ($geminiJob -and $geminiJob.State -ne 'Running') {
                $out = Receive-Job $geminiJob | Out-String
                Remove-Job $geminiJob -Force
                $geminiJob = $null
                $parsed = @(ConvertFrom-AgyUsage $out)
                if ($parsed.Count -gt 0) { $geminiUsage = $parsed; $geminiErr = $null } else { $geminiErr = 'could not parse `agy -p /usage`' }
            } elseif (-not $geminiJob -and ((Get-Date) - $geminiAt).TotalSeconds -ge 300) {
                $geminiAt = Get-Date
                $geminiJob = Start-Job { Set-Location $HOME; agy -p '/usage' 2>&1 }
            }
            $lines.Add("  $esc[96mGemini$esc[0m  $esc[90m(agy -p /usage, every 5 min)$esc[0m")
            if ($geminiUsage.Count -gt 0) {
                foreach ($u in $geminiUsage) {
                    $resetTxt = if ($u.Reset) { "resets in $(Format-Span ($u.Reset - (Get-Date))) ($($u.Reset.ToString('dd/MM HH:mm')))" } else { '' }
                    $lines.Add(("  {0,-38} {1} {2,5:N1}%  {3}" -f $u.Label, (Get-Bar $u.Pct 20), $u.Pct, $resetTxt))
                }
            } elseif ($geminiErr) { $lines.Add("  $esc[91m$geminiErr$esc[0m") }
            else { $lines.Add("  $esc[90mloading...$esc[0m") }

            # Share a compact summary with the WezTerm status bar (it reads this file; the pane must be open to refresh it).
            if (((Get-Date) - $summaryAt).TotalSeconds -ge 30 -or ($claudeUsage.Count -gt 0 -and -not $summaryHasClaude)) {
                $summaryAt = Get-Date
                $summaryHasClaude = $claudeUsage.Count -gt 0
                $unix = { param($d) if ($d) { [int64]([DateTimeOffset]$d).ToUnixTimeSeconds() } else { $null } }
                $cs = $claudeUsage | Where-Object { $_.Label -like 'session*' } | Select-Object -First 1
                $cw = $claudeUsage | Where-Object { $_.Label -like 'week*' } | Select-Object -First 1
                $summary = [ordered]@{
                    updated = [int64]([DateTimeOffset](Get-Date)).ToUnixTimeSeconds()
                    claude  = [ordered]@{
                        session = if ($cs) { [ordered]@{ pct = $cs.Pct; reset = (& $unix $cs.Reset) } }
                        week    = if ($cw) { [ordered]@{ pct = $cw.Pct; reset = (& $unix $cw.Reset) } }
                    }
                    codex   = if ($codex) { [ordered]@{
                            h5   = [ordered]@{ pct = $codex.Primary.used_percent; reset = $codex.Primary.resets_at }
                            week = [ordered]@{ pct = $codex.Secondary.used_percent; reset = $codex.Secondary.resets_at }
                        } }
                }
                $summary | ConvertTo-Json -Depth 5 -Compress | Set-Content -Path (Join-Path $HOME '.wezterm-ai-usage.json') -Encoding utf8
            }
        }

        if ($showProcs) {
            if ($lines.Count -gt 0) { $lines.Add('') }
            # Per-process CPU = delta of processor time between samples; processes grouped by name.
            $now = $clock.Elapsed.TotalSeconds
            $dt = [math]::Max(0.1, $now - $lastT)
            $lastT = $now
            $curCpu = @{}
            $procs = foreach ($p in (Get-Process | Where-Object { $_.ProcessName -ne 'Idle' })) {
                $t = [double]$p.TotalProcessorTime.TotalSeconds
                $curCpu[$p.Id] = $t
                $d = if ($prevCpu.ContainsKey($p.Id)) { $t - $prevCpu[$p.Id] } else { 0 }
                [pscustomobject]@{ Name = $p.ProcessName; Cpu = 100 * $d / $dt / $cores; Mem = $p.WorkingSet64 }
            }
            $prevCpu = $curCpu
            $groups = $procs | Group-Object Name | ForEach-Object {
                [pscustomobject]@{
                    Name  = $_.Name
                    Count = $_.Count
                    Cpu   = ($_.Group | Measure-Object Cpu -Sum).Sum
                    Mem   = ($_.Group | Measure-Object Mem -Sum).Sum
                }
            }
            $sorted = if ($sortBy -eq 'cpu') { $groups | Sort-Object Cpu -Descending } else { $groups | Sort-Object Mem -Descending }

            $cpuTag = if ($sortBy -eq 'cpu') { "$esc[1;93m[c] CPU$esc[0m" } else { "$esc[90m[c] CPU$esc[0m" }
            $ramTag = if ($sortBy -eq 'ram') { "$esc[1;93m[m] RAM$esc[0m" } else { "$esc[90m[m] RAM$esc[0m" }
            $lines.Add("$esc[1;96mTOP PROCESSES$esc[0m  sort: $cpuTag  $ramTag  $esc[90m|  Ctrl+C = quit$esc[0m")
            $lines.Add(("$esc[90m  {0,-28} {1,7} {2,10} {3,5}$esc[0m" -f 'NAME', 'CPU %', 'RAM', 'PROCS'))
            $room = [Console]::WindowHeight - $lines.Count - 1
            $top = [math]::Max(5, [math]::Min(20, $room))
            foreach ($g in ($sorted | Select-Object -First $top)) {
                $name = if ($g.Name.Length -gt 28) { $g.Name.Substring(0, 28) } else { $g.Name }
                $lines.Add(("  {0,-28} {1,6:N1}% {2,7:N0} MB {3,5}" -f $name, $g.Cpu, ($g.Mem / 1MB), $g.Count))
            }
        }

        [Console]::SetCursorPosition(0, 0)
        # Never write more rows than the pane has: the last line would scroll everything up and push the top off screen.
        foreach ($l in ($lines | Select-Object -First ([math]::Max(1, [Console]::WindowHeight - 1)))) { Write-Host "$l$esc[K" }
        Write-Host "$esc[J" -NoNewline

        if ($showProcs) {
            while ([Console]::KeyAvailable) {
                switch ([Console]::ReadKey($true).KeyChar.ToString().ToLower()) {
                    'c' { $sortBy = 'cpu' }
                    'm' { $sortBy = 'ram' }
                    'r' { $sortBy = 'ram' }
                }
            }
        }

        # Only the system pane is paced by Get-Counter; the others sleep (processes less often, it is the costly one).
        if (-not $showSystem) { Start-Sleep -Seconds $(if ($Mode -eq 'procs') { 2 } else { 1 }) }
    }
}
finally {
    [Console]::CursorVisible = $true
}
