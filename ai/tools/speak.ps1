# Read text aloud with the Microsoft Edge neural voice en-US-AndrewMultilingualNeural (needs internet) and wait until playback ends.
# Usage:
#   pwsh ai/tools/speak.ps1 -Text 'Xin chào'
#   pwsh ai/tools/speak.ps1 -Path note.txt
#   'Xin chào' | pwsh ai/tools/speak.ps1
# Requires: pip install edge-tts
param(
    [string]$Text,
    [string]$Path,
    [string]$Voice = 'en-US-AndrewMultilingualNeural',
    [string]$Rate = '+0%'
)
$ErrorActionPreference = 'Stop'

if ($Path) { $Text = Get-Content -LiteralPath $Path -Raw -Encoding utf8 }
elseif (-not $Text) { $Text = [Console]::In.ReadToEnd() }
if (-not $Text -or -not $Text.Trim()) { throw 'speak.ps1: no text to read.' }
if (-not (Get-Command edge-tts -ErrorAction SilentlyContinue)) { throw 'speak.ps1: edge-tts not found. Run: pip install edge-tts' }

$tmp = Join-Path ([IO.Path]::GetTempPath()) ("speak-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
    $txt = Join-Path $tmp 'in.txt'
    $mp3 = Join-Path $tmp 'out.mp3'
    [IO.File]::WriteAllText($txt, $Text, [Text.UTF8Encoding]::new($false))

    # edge-tts sometimes returns "No audio received" on a transient network error, so retry.
    $ok = $false
    foreach ($attempt in 1..3) {
        edge-tts --voice $Voice --rate=$Rate --file $txt --write-media $mp3 2>$null
        if ($LASTEXITCODE -eq 0 -and (Test-Path $mp3) -and (Get-Item $mp3).Length -gt 0) { $ok = $true; break }
        Start-Sleep -Seconds 1
    }
    if (-not $ok) { throw 'speak.ps1: edge-tts failed after 3 attempts (check internet connection).' }

    Add-Type -AssemblyName PresentationCore
    $player = New-Object System.Windows.Media.MediaPlayer
    $player.Open([Uri]$mp3)
    $player.Play()
    $wait = 0
    while (-not $player.NaturalDuration.HasTimeSpan -and $wait -lt 100) { Start-Sleep -Milliseconds 100; $wait++ }
    if ($player.NaturalDuration.HasTimeSpan) {
        Start-Sleep -Milliseconds ([int]$player.NaturalDuration.TimeSpan.TotalMilliseconds + 500)
    }
    $player.Close()
} finally {
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
