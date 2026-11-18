# Service health: /health/ready and /health/live of the API (the endpoints deployment.py smoke-tests), plus Docker's own
# health state. API URLs come from -Urls (comma separated, set ops_health_urls in ~/.wezterm.lua) and from any running
# container with "api" in its name that publishes a port.
param([string]$Repo, [string]$Urls = '')
$bases = New-Object System.Collections.Generic.List[string]
foreach ($u in ($Urls -split ',' | Where-Object { $_.Trim() })) { $bases.Add($u.Trim().TrimEnd('/')) }
$dockerUp = [bool](Get-Process 'Docker Desktop' -ErrorAction SilentlyContinue)
$ps = @()
if ($dockerUp) {
    $ps = @(docker ps --format '{{.Names}}|{{.Status}}|{{.Ports}}' 2>$null)
    foreach ($l in $ps) {
        $a = $l -split '\|'
        if ($a[0] -match 'api' -and $a[2] -match ':(\d+)->8080') { $u = 'http://localhost:' + $Matches[1]; if (-not $bases.Contains($u)) { $bases.Add($u) } }
    }
}
if (-not $bases.Count) { 'No API URL to probe: no api container is running and ops_health_urls is empty.' }
foreach ($b in $bases) {
    foreach ($path in '/health/ready', '/health/live') {
        $sw = [Diagnostics.Stopwatch]::StartNew()
        try {
            $r = Invoke-WebRequest -Uri ($b + $path) -TimeoutSec 4 -SkipHttpErrorCheck -ErrorAction Stop
            $state = if ($r.StatusCode -eq 200) { 'healthy' } else { 'unhealthy (HTTP ' + $r.StatusCode + ')' }
        }
        catch { $state = 'down' }
        '{0,-30} {1,-14} {2,5}ms  {3}' -f $b, $path, $sw.ElapsedMilliseconds, $state
    }
    # Deployed version (best effort: sends X-Api-Key when HRM_API_KEY is set, otherwise the call may be refused).
    try {
        $hdr = @{}; if ($env:HRM_API_KEY) { $hdr['X-Api-Key'] = $env:HRM_API_KEY }
        $v = Invoke-RestMethod -Uri ($b + '/api/version') -Headers $hdr -TimeoutSec 4 -ErrorAction Stop
        $txt = ($v | ConvertTo-Json -Compress -Depth 3)
        if ($txt.Length -gt 90) { $txt = $txt.Substring(0, 90) + '...' }
        '{0,-30} {1,-14} {2}' -f $b, '/api/version', $txt
    }
    catch { '{0,-30} {1,-14} {2}' -f $b, '/api/version', 'unavailable (set HRM_API_KEY?)' }
}
''
if (-not $dockerUp) { 'Docker Desktop is not running'; return }
$bad = @($ps | Where-Object { $_ -match 'unhealthy|restarting' })
'CONTAINERS  {0} running, {1} unhealthy' -f $ps.Count, $bad.Count
foreach ($l in $bad) { '  ! ' + ($l -split '\|')[0] + ': ' + ($l -split '\|')[1] }

