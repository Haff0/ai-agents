# Recent IIS-related warnings and errors from the Windows Application and System logs (readable without
# administrator): WAS / W3SVC, the IIS AspNetCore module, ASP.NET, and .NET Runtime / Application Error / Application
# Hang entries that mention w3wp or IIS (other programs' crashes are left out).
param([string]$Repo, [int]$Days = 7, [int]$Max = 40)
if (-not (Get-Service W3SVC -ErrorAction SilentlyContinue)) { 'IIS is not installed on this machine.'; return }
$since = (Get-Date).AddDays(-$Days)
$rows = New-Object System.Collections.Generic.List[object]
$sources = @(
    @{ Log = 'System'; Provider = 'Microsoft-Windows-WAS'; Filter = $false },
    @{ Log = 'System'; Provider = 'Microsoft-Windows-IIS-W3SVC'; Filter = $false },
    @{ Log = 'System'; Provider = 'Microsoft-Windows-IIS-W3SVC-WP'; Filter = $false },
    @{ Log = 'Application'; Provider = 'IIS AspNetCore Module V2'; Filter = $false },
    @{ Log = 'Application'; Provider = 'IIS Express AspNetCore Module V2'; Filter = $false },
    @{ Log = 'Application'; Provider = 'ASP.NET 4.0.30319.0'; Filter = $false },
    @{ Log = 'Application'; Provider = '.NET Runtime'; Filter = $true },
    @{ Log = 'Application'; Provider = 'Application Error'; Filter = $true },
    @{ Log = 'Application'; Provider = 'Application Hang'; Filter = $true }
)
foreach ($s in $sources) {
    try {
        $ev = Get-WinEvent -FilterHashtable @{ LogName = $s.Log; ProviderName = $s.Provider; StartTime = $since; Level = 1, 2, 3 } -MaxEvents $Max -ErrorAction Stop
        foreach ($e in $ev) { if (-not $s.Filter -or $e.Message -match 'w3wp|inetsrv|IIS|aspnetcore') { $rows.Add($e) } }
    }
    catch { }
}
if ($rows.Count -eq 0) { "No IIS warnings or errors in the last $Days days."; return }
'{0,-11} {1,-8} {2,-22} {3,5}  {4}' -f 'TIME', 'LEVEL', 'SOURCE', 'ID', 'MESSAGE'
foreach ($e in ($rows | Sort-Object TimeCreated -Descending | Select-Object -First $Max)) {
    $ml = @($e.Message -split "`r?`n" | Where-Object { $_.Trim() }); $msg = if ($ml.Count) { $ml[0].Trim() } else { "" }; if ($ml.Count -gt 1 -and $msg.Length -lt 40) { $msg += " | " + $ml[1].Trim() }
    if ($msg.Length -gt 110) { $msg = $msg.Substring(0, 109) + '~' }
    $src = if ($e.ProviderName.Length -gt 22) { $e.ProviderName.Substring(0, 21) + '~' } else { $e.ProviderName }
    '{0:MM-dd HH:mm}  {1,-8} {2,-22} {3,5}  {4}' -f $e.TimeCreated, $e.LevelDisplayName, $src, $e.Id, $msg
}
