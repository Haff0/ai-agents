# IIS on this machine: services, sites and app pools (needs an elevated WezTerm to read the IIS configuration),
# worker processes, and an HTTP probe of the sites' bindings (http://localhost/ when they cannot be read).
param([string]$Repo)
$svc = @(Get-Service W3SVC, WAS -ErrorAction SilentlyContinue)
if (-not $svc) { 'IIS is not installed on this machine.'; return }
'SERVICES  ' + (($svc | ForEach-Object { '{0} {1}' -f $_.Name, $_.Status.ToString().ToLower() }) -join ' | ')
''
$appcmd = Join-Path $env:windir 'System32\inetsrv\appcmd.exe'
$urls = New-Object System.Collections.Generic.List[string]
$cfgOk = $false
if (Test-Path -LiteralPath $appcmd) {
    $sites = @(& $appcmd list site 2>&1)
    if ($LASTEXITCODE -eq 0) {
        $cfgOk = $true
        'SITES'
        foreach ($l in $sites) {
            if ($l -match '^SITE "(?<n>[^"]+)" \(id:(?<id>\d+),bindings:(?<b>.*),state:(?<s>\w+)\)') {
                '  {0,-26} {1,-8} {2}' -f $Matches.n, $Matches.s, $Matches.b
                if ($Matches.s -eq 'Started') {
                    foreach ($b in ($Matches.b -split ',')) {
                        if ($b -match '^(?<p>https?)/[^:]*:(?<port>\d+):(?<h>.*)$') {
                            $h = if ($Matches.h -and $Matches.h -ne '*') { $Matches.h } else { 'localhost' }
                            $u = '{0}://{1}:{2}/' -f $Matches.p, $h, $Matches.port
                            if (-not $urls.Contains($u)) { $urls.Add($u) }
                        }
                    }
                }
            }
        }
        ''
        'APP POOLS'
        foreach ($l in @(& $appcmd list apppool 2>&1)) {
            if ($l -match '^APPPOOL "(?<n>[^"]+)" \(MgdVersion:(?<v>[^,]*),MgdMode:(?<m>[^,]*),state:(?<s>\w+)\)') {
                $rt = if ($Matches.v) { $Matches.v } else { 'no managed code' }
                '  {0,-26} {1,-8} {2}' -f $Matches.n, $Matches.s, $rt
            }
        }
        ''
    }
}
if (-not $cfgOk) {
    'Sites and app pools are hidden: this terminal is not elevated (IIS reads its config as administrator only).'
    'Run WezTerm as administrator to list them. Probing http://localhost/ instead.'
    ''
    $urls.Add('http://localhost/')
}
# Pool names without administrator: worker counters are named "<pid>_<pool>", HTTP.sys has one request queue per pool.
$poolOfPid = @{}
try { foreach ($s in (Get-Counter '\W3SVC_W3WP(*)\Active Requests' -ErrorAction Stop).CounterSamples) { if ($s.InstanceName -match '^(\d+)_(.+)$') { $poolOfPid[[int]$Matches[1]] = $Matches[2] } } } catch { }
if (-not $cfgOk) {
    try {
        $qn = @((Get-Counter '\HTTP Service Request Queues(*)\CurrentQueueSize' -ErrorAction Stop).CounterSamples | ForEach-Object { $_.InstanceName } | Sort-Object -Unique | Where-Object { $_ -ne '_total' -and $_ -notlike '---*' })
        if ($qn) {
            'APP POOLS (HTTP.sys queues)'
            foreach ($q in $qn) { $on = @($poolOfPid.Values | Where-Object { $_ -eq $q }).Count; '  {0,-26} {1}' -f $q, $(if ($on) { 'worker running' } else { 'no worker (idle or stopped)' }) }
            ''
        }
    } catch { }
}
'WORKER PROCESSES'
$w3 = @(Get-Process w3wp -ErrorAction SilentlyContinue)
if (-not $w3) { '  none running (an idle pool stops its worker)' }
else {
    foreach ($p in $w3) {
        $ap = if ($poolOfPid.ContainsKey($p.Id)) { $poolOfPid[$p.Id] } else { "" }
        try { $cl = (Get-CimInstance Win32_Process -Filter "ProcessId=$($p.Id)" -ErrorAction Stop).CommandLine; if ($cl -match '-ap "([^"]+)"') { $ap = $Matches[1] } } catch { }
        $cpu = if ($null -ne $p.CPU) { '{0:n0}s' -f $p.CPU } else { '-' }
        $since = try { $p.StartTime.ToString('MM-dd HH:mm') } catch { '-' }
        '  w3wp {0,-7} {1,-22} {2,6:n0} MB  CPU {3}  since {4}' -f $p.Id, $ap, ($p.WorkingSet64 / 1MB), $cpu, $since
    }
}
''
'PROBE'
foreach ($u in $urls) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try {
        $r = Invoke-WebRequest -Uri $u -TimeoutSec 4 -SkipHttpErrorCheck -SkipCertificateCheck -ErrorAction Stop
        $state = if ($r.StatusCode -lt 400) { 'up (HTTP ' + $r.StatusCode + ')' } elseif ($r.StatusCode -ge 500) { 'error (HTTP ' + $r.StatusCode + ')' } else { 'HTTP ' + $r.StatusCode }
    }
    catch { $state = 'down' }
    '  {0,-34} {1,5}ms  {2}' -f $u, $sw.ElapsedMilliseconds, $state
}
# Today's 5xx count from the IIS request log, when the log folder is readable.
try {
    $f = Get-ChildItem 'C:\inetpub\logs\LogFiles' -Recurse -Filter ('u_ex' + (Get-Date -Format 'yyMMdd') + '.log') -ErrorAction Stop | Select-Object -First 1
    if ($f) {
        $n5 = 0; $n4 = 0; $tot = 0
        foreach ($l in [IO.File]::ReadLines($f.FullName)) { if ($l -match ' (\d{3}) \d+ \d+ \d+ \d+\s*$') { $tot++; if ($Matches[1] -ge 500) { $n5++ } elseif ($Matches[1] -ge 400) { $n4++ } } }
        ''
        'LOG TODAY  {0} requests | {1} client errors (4xx) | {2} server errors (5xx)' -f $tot, $n4, $n5
    }
} catch { }
