# Read text aloud with Microsoft Edge neural voice (needs internet) or Windows offline voice.
# Usage:
#   pwsh ai/tools/speak.ps1 -Text 'Xin chào'
#   pwsh ai/tools/speak.ps1 -Path note.txt
#   'Xin chào' | pwsh ai/tools/speak.ps1
#   pwsh ai/tools/speak.ps1 -Offline -Text 'Xin chào'   # uses Windows offline System.Speech
#   pwsh ai/tools/speak.ps1 -Background -Text 'Hello'   # returns at once; speech plays later
# Requires: python -m pip install edge-tts for online neural voices (falls back to System.Speech if edge-tts is missing).
# With -Background the playback error cannot reach the caller; it is appended to speak-error.log in the temp folder.
param(
    [string]$Text,
    [string]$Path,
    [string]$Voice = 'en-US-AndrewMultilingualNeural',
    [string]$Rate = '+0%',
    [switch]$Background,
    [switch]$DeleteInput,
    [switch]$Offline
)
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
$inputPath = $Path

try {
    if ($Path) { $Text = Get-Content -LiteralPath $Path -Raw -Encoding utf8 }
    elseif (-not $Text) { $Text = [Console]::In.ReadToEnd() }
    if (-not $Text -or -not $Text.Trim()) { throw 'speak.ps1: no text to read.' }

    # Prefer the edge-tts executable; fall back to `python -m edge_tts` when pip's Scripts folder is not on PATH.
    $edgeExe = $null
    $edgeArgs = @()
    $edgeCmd = Get-Command edge-tts -ErrorAction SilentlyContinue
    if ($edgeCmd) { $edgeExe = $edgeCmd.Source }
    else {
        $py = Get-Command python -ErrorAction SilentlyContinue
        if ($py) { & $py.Source -c 'import edge_tts' 2>$null }
        if ($py -and $LASTEXITCODE -eq 0) { $edgeExe = $py.Source; $edgeArgs = @('-m', 'edge_tts') }
    }
    $hasEdgeTts = [bool]$edgeExe

    if ($Background) {
        # Copy the text so the caller may delete its own file at once, then hand it to a hidden worker and return.
        $queued = Join-Path ([IO.Path]::GetTempPath()) ("speak-queued-" + [guid]::NewGuid().ToString('N') + '.txt')
        [IO.File]::WriteAllText($queued, $Text, $utf8)
        $worker = (Get-Process -Id $PID).Path
        $argList = @('-NoProfile', '-File', "`"$PSCommandPath`"", '-Path', "`"$queued`"", '-Voice', $Voice, "-Rate=$Rate", '-DeleteInput')
        if ($Offline -or -not $hasEdgeTts) { $argList += '-Offline' }
        Start-Process -FilePath $worker -WindowStyle Hidden -ArgumentList $argList
        return
    }

    # Offline fallback via Windows System.Speech
    if ($Offline -or -not $hasEdgeTts) {
        $turn = New-Object System.Threading.Mutex($false, 'Local\AiKitSpeak')
        try { [void]$turn.WaitOne() } catch [System.Threading.AbandonedMutexException] { }
        try {
            Add-Type -AssemblyName System.Speech
            $synth = New-Object System.Speech.Synthesis.SpeechSynthesizer
            try { $synth.Speak($Text) } finally { $synth.Dispose() }
        } finally {
            $turn.ReleaseMutex()
            $turn.Dispose()
        }
        return
    }

    $tmp = Join-Path ([IO.Path]::GetTempPath()) ("speak-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmp | Out-Null
    # One speech at a time: a call that arrives while another is still playing waits for its turn.
    $turn = New-Object System.Threading.Mutex($false, 'Local\AiKitSpeak')
    try { [void]$turn.WaitOne() } catch [System.Threading.AbandonedMutexException] { }
    try {
        $txt = Join-Path $tmp 'in.txt'
        $mp3 = Join-Path $tmp 'out.mp3'
        [IO.File]::WriteAllText($txt, $Text, $utf8)

        # edge-tts sometimes returns "No audio received" on a transient network error, so retry.
        $ok = $false
        foreach ($attempt in 1..3) {
            & $edgeExe @edgeArgs --voice $Voice --rate=$Rate --file $txt --write-media $mp3 2>$null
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
        $turn.ReleaseMutex()
        $turn.Dispose()
        Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
    }
} catch {
    if ($DeleteInput) {
        # Detached worker: nobody is watching the console, so leave the error where it can be found.
        $log = Join-Path ([IO.Path]::GetTempPath()) 'speak-error.log'
        Add-Content -LiteralPath $log -Encoding utf8 -Value ("{0:s} {1}" -f (Get-Date), $_.Exception.Message)
        exit 1
    }
    throw
} finally {
    if ($DeleteInput -and $inputPath) { Remove-Item -LiteralPath $inputPath -Force -ErrorAction SilentlyContinue }
}
