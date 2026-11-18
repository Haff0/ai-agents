# All containers with state, CPU and memory (running ones), image and ports.
if (-not (Get-Process 'Docker Desktop' -ErrorAction SilentlyContinue)) { 'Docker Desktop is not running'; return }
$st = @{}
foreach ($l in @(docker stats --no-stream --format '{{.Name}}|{{.CPUPerc}}|{{.MemPerc}}' 2>$null)) { $a = "$l" -split '\|'; if ($a.Count -ge 3) { $st[$a[0]] = $a } }
$rows = @(docker ps -a --format '{{.Names}}|{{.Status}}|{{.Image}}|{{.Ports}}' 2>$null)
if (-not $rows -or -not $rows[0]) { 'No containers.'; return }
'{0,-26} {1,-22} {2,7} {3,7}  {4}' -f 'NAME', 'STATUS', 'CPU', 'MEM', 'IMAGE / PORTS'
foreach ($l in $rows) {
    $a = "$l" -split '\|'
    $s = $st[$a[0]]
    $cpu = if ($s) { $s[1] } else { '-' }; $mem = if ($s) { $s[2] } else { '-' }
    $stat = if ($a[1].Length -gt 22) { $a[1].Substring(0, 22) } else { $a[1] }
    '{0,-26} {1,-22} {2,7} {3,7}  {4} {5}' -f $a[0], $stat, $cpu, $mem, $a[2], $a[3]
}
