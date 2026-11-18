# Bound to Ctrl+Alt+T by the "WezTerm AI" Start Menu shortcut.
# WezTerm already running: bring its window to the front. Not running: start it (gui-startup builds the workspaces).
Add-Type -Namespace Win32 -Name Native -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
[DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
'@

$proc = Get-Process wezterm-gui -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
if ($proc) {
    $h = $proc.MainWindowHandle
    if ([Win32.Native]::IsIconic($h)) { [void][Win32.Native]::ShowWindow($h, 9) }  # SW_RESTORE
    [void][Win32.Native]::SetForegroundWindow($h)
}
else {
    $exe = (Get-Command wezterm-gui -ErrorAction SilentlyContinue).Source
    if (-not $exe) { $exe = 'C:\Program Files\WezTerm\wezterm-gui.exe' }
    Start-Process $exe
}
