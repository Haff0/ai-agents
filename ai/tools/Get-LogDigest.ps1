<#
.SYNOPSIS
  Shrinks task logs to their key fields and splits the result into batches, so an agent reads a digest instead of whole logs.
.DESCRIPTION
  Reads markdown logs (files, or *.md under folders) and keeps only:
  - the title line and the "Trạng thái hiện tại" section;
  - each entry heading (### ...);
  - bullet fields whose label is in -Fields (default Found, Fact, Kết luận, Conclusion, Root cause, Nguyên nhân, Open),
    with their indented continuation lines;
  - any heading whose text matches -Fields, with its body up to the next heading of the same or higher level.
  Code fences are dropped. Each log is capped at -MaxLinesPerLog lines.
  The digest is split into batch files of at most -BatchKB KB (one log is never split), named <OutDir>/batch-NN.md.
  Pure text processing: no LLM call, no Git, nothing outside -OutDir is written.
  Prints one JSON line: logs, inputKB, outputKB, batches, files.
.EXAMPLE
  pwsh -NoProfile -File ai/tools/Get-LogDigest.ps1 -Path documentation/jira-tasks -OutDir $env:TEMP/log-digest -Since 2026-12-01
#>
param(
    [Parameter(Mandatory)][string[]]$Path,
    [Parameter(Mandatory)][string]$OutDir,
    [string[]]$Fields = @('Found', 'Fact', 'Facts', 'Kết luận', 'Conclusion', 'Root cause', 'Nguyên nhân', 'Open'),
    [string]$Filter = '*.md',
    [datetime]$Since,
    [int]$BatchKB = 60,
    [int]$MaxLinesPerLog = 120
)
$ErrorActionPreference = 'Stop'

function Get-LogFiles {
    param([string[]]$Paths)
    foreach ($p in $Paths) {
        if (-not (Test-Path -LiteralPath $p)) { [Console]::Error.WriteLine("[log-digest] skip, path not found: $p"); continue }
        $item = Get-Item -LiteralPath $p
        if ($item.PSIsContainer) { @(Get-ChildItem -LiteralPath $p -Recurse -File -Filter $Filter) }
        else { $item }
    }
}

function Get-HeadingLevel {
    param([string]$Line)
    $m = [regex]::Match($Line, '^(#{1,6})\s')
    if ($m.Success) { return $m.Groups[1].Value.Length }
    return 0
}

# Returns the digest lines of one log.
function Get-Digest {
    param([string[]]$Lines, [regex]$FieldRx)
    $out = [System.Collections.Generic.List[string]]::new()
    $inFence = $false
    $keepLevel = 0      # >0 while inside a kept heading section
    $inBullet = $false  # inside a kept bullet field
    foreach ($line in $Lines) {
        if ($line -match '^\s*(```|~~~)') { $inFence = -not $inFence; continue }
        if ($inFence) { continue }
        $level = Get-HeadingLevel $line
        if ($level -gt 0) {
            $inBullet = $false
            if ($keepLevel -gt 0 -and $level -le $keepLevel) { $keepLevel = 0 }
            $text = $line.TrimStart('#').Trim()
            if ($level -eq 1 -or $level -eq 3) { $out.Add($line); continue }
            if ($text -match '^Trạng thái hiện tại' -or $FieldRx.IsMatch($text)) { $out.Add($line); $keepLevel = $level; continue }
            continue
        }
        if ($keepLevel -gt 0) { if ($line.Trim()) { $out.Add($line) }; continue }
        if ($line -match '^\s*[-*]\s') {
            $label = ($line -replace '^\s*[-*]\s+', '') -replace '^\*\*|^_|^\*', ''
            $inBullet = $FieldRx.IsMatch($label)
            if ($inBullet) { $out.Add($line) }
            continue
        }
        if ($inBullet -and $line -match '^\s{2,}\S') { $out.Add($line); continue }
        $inBullet = $false
    }
    # Drop entry headings left without content (heading followed directly by another heading or the end).
    $clean = [System.Collections.Generic.List[string]]::new()
    for ($i = 0; $i -lt $out.Count; $i++) {
        $isEntry = (Get-HeadingLevel $out[$i]) -eq 3
        $nextLevel = if ($i + 1 -lt $out.Count) { Get-HeadingLevel $out[$i + 1] } else { 1 }
        if ($isEntry -and $nextLevel -gt 0 -and $nextLevel -le 3) { continue }
        $clean.Add($out[$i])
    }
    return , $clean
}

# pwsh -File passes "a,b" as one string: split lists here.
$Path = @($Path | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim().Trim('"', "'") } | Where-Object { $_ })
$Fields = @($Fields | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$escaped = @($Fields | ForEach-Object { [regex]::Escape($_) }) -join '|'
$fieldRx = [regex]::new("^\s*(?:\*\*|_)?(?:$escaped)\b[^:]{0,30}:?", 'IgnoreCase')

$files = @(Get-LogFiles $Path | Sort-Object FullName -Unique)
if ($Since) { $files = @($files | Where-Object { $_.LastWriteTime -ge $Since }) }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$cwd = (Get-Location).Path

$batches = [System.Collections.Generic.List[object]]::new()
$current = [System.Text.StringBuilder]::new()
$inBytes = 0L
foreach ($f in $files) {
    $inBytes += $f.Length
    $lines = @(Get-Content -LiteralPath $f.FullName -Encoding utf8)
    $digest = Get-Digest -Lines $lines -FieldRx $fieldRx
    if ($digest.Count -eq 0) { continue }
    $truncated = $digest.Count -gt $MaxLinesPerLog
    if ($truncated) { $digest = $digest.GetRange(0, $MaxLinesPerLog) }
    $rel = if ($f.FullName.StartsWith($cwd)) { $f.FullName.Substring($cwd.Length + 1) } else { $f.FullName }
    $block = "<!-- source: $rel -->`n" + ($digest -join "`n") + $(if ($truncated) { "`n[... cut at $MaxLinesPerLog lines, read the source for the rest]" } else { '' }) + "`n`n"
    $blockBytes = [Text.Encoding]::UTF8.GetByteCount($block)
    $curBytes = [Text.Encoding]::UTF8.GetByteCount($current.ToString())
    if ($curBytes -gt 0 -and $curBytes + $blockBytes -gt $BatchKB * 1KB) {
        $batches.Add($current.ToString()); $current = [System.Text.StringBuilder]::new()
    }
    [void]$current.Append($block)
}
if ($current.Length -gt 0) { $batches.Add($current.ToString()) }

$written = @()
$outBytes = 0L
for ($i = 0; $i -lt $batches.Count; $i++) {
    $file = Join-Path $OutDir ('batch-{0:00}.md' -f ($i + 1))
    [IO.File]::WriteAllText($file, $batches[$i], [Text.UTF8Encoding]::new($false))
    $outBytes += [Text.Encoding]::UTF8.GetByteCount($batches[$i])
    $written += $file
}
[pscustomobject]@{
    logs     = $files.Count
    inputKB  = [math]::Round($inBytes / 1KB)
    outputKB = [math]::Round($outBytes / 1KB)
    batches  = $batches.Count
    files    = $written
} | ConvertTo-Json -Compress
