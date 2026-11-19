# Plan 047 Phase 0 spike: check that wezterm cli can spawn, address, write to and read from a PowerShell pane.
# Opens one temporary window and kills its pane at the end. Does not touch ~/.wezterm.lua.
param(
    [string]$Wezterm = 'C:\Program Files\WezTerm\wezterm.exe',
    [string]$Title = 'AI-SHELL-SPIKE'
)

$ErrorActionPreference = 'Stop'

$paneId = [int](& $Wezterm cli spawn --new-window -- pwsh -NoLogo -NoExit).Trim()
try {
    Start-Sleep -Seconds 3

    # Title via OSC so `cli list` can find the pane by title.
    $set = "`$Host.UI.RawUI.WindowTitle = '$Title'`r"
    $set | & $Wezterm cli send-text --pane-id $paneId --no-paste
    Start-Sleep -Seconds 1

    $list = & $Wezterm cli list --format json | ConvertFrom-Json
    $found = $list | Where-Object { $_.pane_id -eq $paneId }
    [pscustomobject]@{
        Step       = 'list'
        PaneId     = $paneId
        PaneTitle  = $found.title
        TitleMatch = ($found.title -like "*$Title*")
    }

    $marker = 'SPIKE-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
    "Write-Output '$marker'; Get-Date -Format o`r" | & $Wezterm cli send-text --pane-id $paneId --no-paste
    Start-Sleep -Seconds 2

    $text = & $Wezterm cli get-text --pane-id $paneId
    [pscustomobject]@{
        Step        = 'get-text'
        MarkerFound = [bool]($text -match $marker)
        Tail        = ($text -split "`n" | Where-Object { $_.Trim() } | Select-Object -Last 4) -join ' | '
    }
}
finally {
    & $Wezterm cli kill-pane --pane-id $paneId
}
