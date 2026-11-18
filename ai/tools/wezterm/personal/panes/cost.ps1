# AI cost forecast and open alerts from the API (api/projects/{id}/cost/forecast and /alerts). Needs the API running
# and three USER environment variables (set once, restart WezTerm): HRM_API_URL (e.g. http://localhost:8080),
# HRM_API_KEY (sent as X-Api-Key) and HRM_PROJECT_ID (a GUID). The key is never written to a file by this config.
param([string]$Repo)
$u = $env:HRM_API_URL; $k = $env:HRM_API_KEY; $proj = $env:HRM_PROJECT_ID
if (-not ($u -and $k -and $proj)) {
    'Not configured. Set these user environment variables, then restart WezTerm:'
    '  HRM_API_URL      base URL of the API, e.g. http://localhost:8080'
    '  HRM_API_KEY      an API key with work:read scope'
    '  HRM_PROJECT_ID   project GUID'
    return
}
$h = @{ 'X-Api-Key' = $k }
$base = ($u.TrimEnd('/')) + "/api/projects/$proj/cost"
function Show-Flat($o, [string]$prefix, [int]$depth) {
    foreach ($p in $o.PSObject.Properties) {
        $v = $p.Value; $name = if ($prefix) { "$prefix.$($p.Name)" } else { $p.Name }
        if ($null -eq $v) { continue }
        if ($v -is [string] -or $v -is [ValueType]) { '{0,-40} {1}' -f $name, $v }
        elseif ($v -is [System.Collections.IEnumerable]) { '{0,-40} {1} item(s)' -f $name, @($v).Count }
        elseif ($depth -gt 0) { Show-Flat $v $name ($depth - 1) }
    }
}
try {
    'FORECAST'
    Show-Flat (Invoke-RestMethod -Uri "$base/forecast" -Headers $h -TimeoutSec 8) '' 2
}
catch { 'forecast failed: ' + $_.Exception.Message; return }
''
try {
    $al = Invoke-RestMethod -Uri "$base/alerts?state=open" -Headers $h -TimeoutSec 8
    $items = if ($al.items) { @($al.items) } else { @($al) }
    'OPEN ALERTS: {0}' -f $items.Count
    foreach ($a in ($items | Select-Object -First 8)) { '  {0,-9} {1,-9} {2}' -f $a.severity, $a.kind, $a.message }
}
catch { 'alerts failed: ' + $_.Exception.Message }
