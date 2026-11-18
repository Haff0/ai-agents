# IIS traffic from performance counters (readable without administrator): per site, per app pool, per ASP.NET app,
# the HTTP.sys request queues and the TCP connections on ports 80/443.
param([string]$Repo)
if (-not (Get-Service W3SVC -ErrorAction SilentlyContinue)) { 'IIS is not installed on this machine.'; return }
function Sample([string[]]$paths) { try { (Get-Counter -Counter $paths -ErrorAction Stop).CounterSamples } catch { @() } }
function Pick($samples, [string]$inst, [string]$name) { ($samples | Where-Object { $_.InstanceName -eq $inst -and $_.Path -like "*\$name" } | Select-Object -First 1).CookedValue }
function N($v, [string]$f = 'n0') { if ($null -eq $v) { '-' } else { ('{0:' + $f + '}') -f $v } }

$ws = Sample '\Web Service(*)\Current Connections', '\Web Service(*)\Total Method Requests/sec', '\Web Service(*)\Bytes Total/sec', '\Web Service(*)\Not Found Errors/sec', '\Web Service(*)\Locked Errors/sec'
'SITES (performance counters)'
'  {0,-26} {1,6} {2,8} {3,10} {4,6}' -f 'SITE', 'CONN', 'REQ/S', 'KB/S', 'ERRORS'
$sites = @($ws | ForEach-Object { $_.InstanceName } | Sort-Object -Unique | Where-Object { $_ -ne '_total' })
foreach ($s in $sites + '_total') {
    $err = [double](Pick $ws $s 'Not Found Errors/sec') + [double](Pick $ws $s 'Locked Errors/sec')
    '  {0,-26} {1,6} {2,8} {3,10} {4,6}' -f $(if ($s -eq '_total') { 'all sites' } else { $s }), (N (Pick $ws $s 'Current Connections')), (N (Pick $ws $s 'Total Method Requests/sec') 'n1'), (N ((Pick $ws $s 'Bytes Total/sec') / 1KB) 'n1'), (N $err 'n1')
}
''
$wp = Sample '\W3SVC_W3WP(*)\Requests / Sec', '\W3SVC_W3WP(*)\Active Requests', '\W3SVC_W3WP(*)\Active Threads Count'
'APP POOL WORKERS'
'  {0,-28} {1,8} {2,8} {3,8}' -f 'POOL (pid)', 'REQ/S', 'ACTIVE', 'THREADS'
$insts = @($wp | ForEach-Object { $_.InstanceName } | Sort-Object -Unique | Where-Object { $_ -ne '_total' })
if (-not $insts) { '  no worker process running' }
foreach ($i in $insts) {
    $label = if ($i -match '^(\d+)_(.+)$') { '{0} ({1})' -f $Matches[2], $Matches[1] } else { $i }
    '  {0,-28} {1,8} {2,8} {3,8}' -f $label, (N (Pick $wp $i 'Requests / Sec') 'n1'), (N (Pick $wp $i 'Active Requests')), (N (Pick $wp $i 'Active Threads Count'))
}
''
$asp = Sample '\ASP.NET Applications(*)\Requests/Sec', '\ASP.NET Applications(*)\Errors Total/Sec', '\ASP.NET Applications(*)\Requests Queued', '\ASP.NET Applications(*)\Request Execution Time'
$apps = @($asp | ForEach-Object { $_.InstanceName } | Sort-Object -Unique | Where-Object { $_ -notmatch '^__total__$|^_total_$' })
if ($apps) {
    'ASP.NET APPLICATIONS (.NET Framework)'
    '  {0,-34} {1,7} {2,8} {3,7} {4,8}' -f 'APPLICATION', 'REQ/S', 'ERR/S', 'QUEUED', 'EXEC ms'
    foreach ($a in $apps) {
        $nm = if ($a.Length -gt 34) { $a.Substring(0, 33) + '~' } else { $a }
        '  {0,-34} {1,7} {2,8} {3,7} {4,8}' -f $nm, (N (Pick $asp $a 'Requests/Sec') 'n1'), (N (Pick $asp $a 'Errors Total/Sec') 'n1'), (N (Pick $asp $a 'Requests Queued')), (N (Pick $asp $a 'Request Execution Time'))
    }
    ''
}
$q = Sample '\HTTP Service Request Queues(*)\CurrentQueueSize', '\HTTP Service Request Queues(*)\RejectedRequests', '\HTTP Service Request Queues(*)\ArrivalRate'
$qs = @($q | ForEach-Object { $_.InstanceName } | Sort-Object -Unique | Where-Object { $_ -ne '_total' })
if ($qs) {
    'HTTP.SYS QUEUES (one per app pool)'
    '  {0,-30} {1,7} {2,9} {3,9}' -f 'QUEUE', 'LENGTH', 'REJECTED', 'ARRIVAL/S'
    foreach ($i in $qs) { '  {0,-30} {1,7} {2,9} {3,9}' -f $i, (N (Pick $q $i 'CurrentQueueSize')), (N (Pick $q $i 'RejectedRequests')), (N (Pick $q $i 'ArrivalRate') 'n1') }
    ''
}
$tcp = @(Get-NetTCPConnection -LocalPort 80, 443 -ErrorAction SilentlyContinue)
$est = @($tcp | Where-Object State -eq 'Established').Count
$wait = @($tcp | Where-Object State -eq 'TimeWait').Count
'TCP 80/443   {0} established | {1} time-wait | {2} listening' -f $est, $wait, @($tcp | Where-Object State -eq 'Listen').Count
