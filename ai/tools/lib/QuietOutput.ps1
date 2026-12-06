# Pure helpers that shrink long build/test output into a few lines (errors, failed tests, totals, tail).
# Shared by ai/tools/Invoke-Quiet.ps1, ai-project/tools/Deliver-JiraTask.ps1 and ai/tools/lib/Orchestrator.ps1.
# Dot-source this file; it defines functions only.

# One line per failed test in a `dotnet test` console log: its name and the first lines of its error message.
function Get-FailedTestSummary([string[]]$Lines) {
    $namePattern = '^\s+Failed\s+(.+?)\s+\[(?:<\s*)?\d[^\]]*(?:ms|s|m|h)\]\s*$'
    for ($i = 0; $i -lt $Lines.Count; $i++) {
        if ($Lines[$i] -cnotmatch $namePattern) { continue }
        $name = $Matches[1]
        $message = @()
        if ($i + 1 -lt $Lines.Count -and $Lines[$i + 1].Trim() -eq 'Error Message:') {
            for ($j = $i + 2; $j -lt $Lines.Count -and $message.Count -lt 3; $j++) {
                $text = $Lines[$j].Trim()
                if ($text -match '^(Stack Trace|Standard \w+ Messages):$' -or $Lines[$j] -cmatch $namePattern) { break }
                if ($text) { $message += $text } elseif ($message.Count -gt 0) { break }
            }
        }
        $detail = $message -join ' | '
        if ($detail.Length -gt 300) { $detail = $detail.Substring(0, 300) + '...' }
        if ($detail) { "FAIL ${name}: $detail" } else { "FAIL $name" }
    }
}

# Summary of a console log: unique error lines, failed tests and the totals lines. Returns
# @{ Lines = <summary lines>; Fallback = <true when nothing matched and Lines is just the last lines> }.
function Get-QuietSummary {
    param([string[]]$Lines, [int]$FallbackTail = 15, [int]$MaxErrors = 10, [int]$MaxFailedTests = 10, [int]$MaxTotals = 15)
    $Lines = @($Lines)
    $errorPattern = '(?i)\berror\s+[A-Z]+\d+'
    $totalPattern = '(?i)(Build succeeded|Build FAILED|Error\(s\)|Warning\(s\)|Time Elapsed|Passed!|Failed!|Total tests:|exit=)'
    # dotnet prints an error inline and again in the final summary, sometimes behind a "1>" node prefix.
    $errors = @($Lines | Where-Object { $_ -match $errorPattern } |
            ForEach-Object { $_.Trim() -replace '^\d+(:\d+)?>\s*', '' } | Select-Object -Unique)
    $totals = @($Lines | Where-Object { $_ -match $totalPattern -and $_ -notmatch $errorPattern } | Select-Object -Last $MaxTotals)
    $failed = @(Get-FailedTestSummary $Lines)
    if ($errors.Count -eq 0 -and $failed.Count -eq 0 -and $totals.Count -eq 0) {
        return [pscustomobject]@{ Lines = @($Lines | Select-Object -Last $FallbackTail); Fallback = $true }
    }
    # The first errors are kept because later ones often follow from them; totals are never pushed out by errors.
    $shown = @($errors | Select-Object -First $MaxErrors)
    if ($errors.Count -gt $shown.Count) { $shown += "... $($errors.Count - $shown.Count) more unique error(s) in the log file" }
    $shownFailed = @($failed | Select-Object -First $MaxFailedTests)
    if ($failed.Count -gt $shownFailed.Count) { $shownFailed += "... $($failed.Count - $shownFailed.Count) more failed test(s) in the log file" }
    return [pscustomobject]@{ Lines = @($shown + $shownFailed + $totals); Fallback = $false }
}

function Get-DotnetSummary([string]$LogPath) {
    if (-not (Test-Path -LiteralPath $LogPath)) { return @() }
    $lines = @(Get-Content -LiteralPath $LogPath)
    return @((Get-QuietSummary -Lines $lines).Lines)
}

function Limit-QuietLine {
    param([string]$Line, [int]$MaxChars = 300)
    if ($null -eq $Line) { return '' }
    if ($Line.Length -le $MaxChars) { return $Line }
    return $Line.Substring(0, $MaxChars) + '...'
}

# Bounded digest for prompts and chat: summary first, then the tail of the log (skipped when the summary already is
# the tail), never longer than MaxChars. The tail is what matters when a command dies without a recognised pattern.
function Get-QuietDigest {
    param([string[]]$Lines, [int]$MaxChars = 3000, [int]$TailLines = 15)
    $Lines = @($Lines)
    if ($Lines.Count -eq 0) { return '' }
    $sum = Get-QuietSummary -Lines $Lines -FallbackTail $TailLines
    $parts = [System.Collections.Generic.List[string]]::new()
    foreach ($l in $sum.Lines) { $parts.Add((Limit-QuietLine $l)) }
    if (-not $sum.Fallback -and $TailLines -gt 0) {
        $parts.Add("--- last $TailLines line(s) ---")
        foreach ($l in ($Lines | Select-Object -Last $TailLines)) { $parts.Add((Limit-QuietLine $l)) }
    }
    $text = ($parts -join "`n").Trim()
    if ($text.Length -le $MaxChars) { return $text }
    # Over budget: keep the head (errors, failed tests) and the very end of the text (totals, tail).
    $marker = "`n...[truncated]...`n"
    $headLen = [int](($MaxChars - $marker.Length) * 0.6)
    $tailLen = $MaxChars - $marker.Length - $headLen
    return $text.Substring(0, $headLen) + $marker + $text.Substring($text.Length - $tailLen)
}
