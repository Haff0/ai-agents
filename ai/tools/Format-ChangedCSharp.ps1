<#
Formats with CSharpier only the lines of .cs files that differ from HEAD.
A new file (not in HEAD) is formatted whole. Unchanged lines of an existing file stay as they are.

  ./ai/tools/Format-ChangedCSharp.ps1 <file or folder> [...]
  ./ai/tools/Format-ChangedCSharp.ps1 -BaselinePath <old version> <file>   # compare with a file instead of HEAD

CSharpier cannot format a range, so each file is formatted whole. The original and the formatted text
are then cut into pairs of line blocks, and a block is taken from the formatted text only when it
touches the Git changes and holds the same code as the original block (only whitespace and trailing
commas differ). A block that also covers neighbouring lines is taken entirely, because splitting it
could break the code. Where the formatter moves code (for example sorting usings) the original lines
stay. A line diff of the two texts is never applied directly: it can split one replacement into
separate delete and insert hunks, and taking only some of them loses or duplicates code.
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    [Parameter(Mandatory = $true, ValueFromRemainingArguments = $true)]
    [string[]]$Path,
    [string]$BaselinePath
)

$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $PSScriptRoot 'git/lib/GitGateway.ps1')

# Native commands write warnings to stderr; that must not stop the script.
function Invoke-Native([scriptblock]$Command) {
    $ErrorActionPreference = 'Continue'
    & $Command 2>$null
}

function Get-Hunks([string[]]$DiffOutput) {
    foreach ($line in $DiffOutput) {
        if ($line -match '^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@') {
            [pscustomobject]@{
                OldStart = [int]$Matches[1]
                OldCount = if ($Matches[2]) { [int]$Matches[2] } else { 1 }
                NewStart = [int]$Matches[3]
                NewCount = if ($Matches[4]) { [int]$Matches[4] } else { 1 }
            }
        }
    }
}

function Get-FileHunks([string]$Before, [string]$After) {
    $diff = Invoke-Native {
        Invoke-GatedGit -GitArgs '-c', 'core.autocrlf=false', '-c', 'core.safecrlf=false', 'diff', '--no-index', '--no-color', '--no-ext-diff',
        '--ignore-cr-at-eol', '--diff-algorithm=histogram', '-U0', '--', $Before, $After
    }
    if ($LASTEXITCODE -gt 1) { throw "git diff --no-index failed for $After" }
    Get-Hunks $diff
}

# Line ranges of the working file that differ from HEAD (or from the baseline file). A different line
# ending alone is no change: an editor can rewrite every ending of a file that mixes them. A pure deletion
# gives an empty range (Start = End + 1), so only a block spanning that exact point matches it.
function Get-ChangedRanges([string]$Directory, [string]$File) {
    if ($BaselinePath) {
        $hunks = Get-FileHunks (Resolve-Path -LiteralPath $BaselinePath).ProviderPath $File
    } else {
        $diff = Invoke-Native { Invoke-GatedGit -Root $Directory -GitArgs 'diff', '--no-color', '--no-ext-diff', '--ignore-cr-at-eol', '-U0', 'HEAD', '--', $File }
        if ($LASTEXITCODE -ne 0) { throw "git diff failed for $File" }
        $hunks = Get-Hunks $diff
    }
    foreach ($hunk in $hunks) {
        if ($hunk.NewCount -eq 0) {
            [pscustomobject]@{ Start = $hunk.NewStart + 1; End = $hunk.NewStart }
        } else {
            [pscustomobject]@{ Start = $hunk.NewStart; End = $hunk.NewStart + $hunk.NewCount - 1 }
        }
    }
}

# True when the lines Start+1 .. Start+Count of the original (Count 0: the point after line Start) touch a change.
function Test-Overlap([int]$Start, [int]$Count, $Ranges) {
    foreach ($range in $Ranges) {
        if ($Count -eq 0) {
            if ($Start -ge $range.Start - 1 -and $Start -le $range.End) { return $true }
        } elseif ($Start + 1 -le $range.End -and $Start + $Count -ge $range.Start) {
            return $true
        }
    }
    return $false
}

function Split-Lines([string]$Text) {
    return , @([regex]::Split($Text, '(?<=\n)') | Where-Object { $_ -ne '' })
}

# The code of a text without its layout. Tokens are words and single symbols; a trailing comma before
# "}" or "]" is left out because the formatter adds and removes it. Before[i] is the number of tokens
# in front of line i, Inside[i] is true when line i starts inside a multi-line raw string.
function Get-Code($Lines) {
    $all = [System.Collections.Generic.List[string]]::new()
    $lineEnds = [int[]]::new($Lines.Count)
    for ($i = 0; $i -lt $Lines.Count; $i++) {
        foreach ($match in [regex]::Matches($Lines[$i], '\w+|[^\w\s]')) { $all.Add($match.Value) }
        $lineEnds[$i] = $all.Count
    }

    $tokens = [System.Collections.Generic.List[string]]::new()
    $before = [int[]]::new($Lines.Count + 1)
    $line = 0
    for ($t = 0; $t -lt $all.Count; $t++) {
        while ($line -lt $Lines.Count -and $lineEnds[$line] -le $t) { $line++; $before[$line] = $tokens.Count }
        $next = if ($t + 1 -lt $all.Count) { $all[$t + 1] } else { '' }
        $previous = if ($t -gt 0) { $all[$t - 1] } else { '' }
        # "[,]" is an array rank, not a trailing comma.
        $trailing = $all[$t] -ceq ',' -and ($next -ceq '}' -or ($next -ceq ']' -and $previous -cne '[' -and $previous -cne ','))
        if (-not $trailing) { $tokens.Add($all[$t]) }
    }
    while ($line -lt $Lines.Count) { $line++; $before[$line] = $tokens.Count }

    $inside = [bool[]]::new($Lines.Count + 1)
    $raw = [regex]::Matches(($Lines -join ''), '(?m)(?<quotes>"{3,})[ \t]*\r?\n(?s:.*?)^[ \t]*\k<quotes>')
    if ($raw.Count -gt 0) {
        $offset = 0
        for ($i = 0; $i -lt $Lines.Count; $i++) {
            foreach ($literal in $raw) {
                if ($offset -gt $literal.Index -and $offset -lt $literal.Index + $literal.Length) { $inside[$i] = $true }
            }
            $offset += $Lines[$i].Length
        }
    }
    return [pscustomobject]@{ Tokens = $tokens; Before = $before; Inside = $inside }
}

# For each token count, the first and the last line boundary with exactly that many tokens in front of it.
function Get-Boundaries($Code) {
    $first = @{}
    $last = @{}
    for ($i = 0; $i -lt $Code.Before.Count; $i++) {
        if ($Code.Inside[$i]) { continue }
        $count = $Code.Before[$i]
        if (-not $first.ContainsKey($count)) { $first[$count] = $i }
        $last[$count] = $i
    }
    return [pscustomobject]@{ First = $first; Last = $last }
}

# Cuts both texts into pairs of line blocks, at the line boundaries that fall on the same place in the code.
function Get-Blocks($Old, $New) {
    $oldFile = [System.IO.Path]::GetTempFileName()
    $newFile = [System.IO.Path]::GetTempFileName()
    try {
        [System.IO.File]::WriteAllText($oldFile, (($Old.Tokens -join "`n") + "`n"))
        [System.IO.File]::WriteAllText($newFile, (($New.Tokens -join "`n") + "`n"))
        $hunks = @(Get-FileHunks $oldFile $newFile)
    } finally {
        Remove-Item -LiteralPath $oldFile, $newFile -Force -ErrorAction SilentlyContinue
    }

    # Token positions that match on both sides: every point of the equal runs and the ends of each hunk.
    $points = [System.Collections.Generic.List[int[]]]::new()
    $o = 0
    $n = 0
    foreach ($hunk in $hunks) {
        $oldAt = if ($hunk.OldCount -eq 0) { $hunk.OldStart } else { $hunk.OldStart - 1 }
        $newAt = if ($hunk.NewCount -eq 0) { $hunk.NewStart } else { $hunk.NewStart - 1 }
        while ($o -le $oldAt -and $n -le $newAt) { $points.Add([int[]]($o, $n)); $o++; $n++ }
        $o = $oldAt + $hunk.OldCount
        $n = $newAt + $hunk.NewCount
    }
    while ($o -le $Old.Tokens.Count -and $n -le $New.Tokens.Count) { $points.Add([int[]]($o, $n)); $o++; $n++ }

    $oldBounds = Get-Boundaries $Old
    $newBounds = Get-Boundaries $New
    $oldLine = 0
    $newLine = 0
    $cuts = @(
        foreach ($point in $points) {
            foreach ($side in 'First', 'Last') {
                $i = $oldBounds.$side[$point[0]]
                $j = $newBounds.$side[$point[1]]
                if ($null -ne $i -and $null -ne $j) { , [int[]]($i, $j) }
            }
        }
        , [int[]](($Old.Before.Count - 1), ($New.Before.Count - 1))
    )
    foreach ($cut in $cuts) {
        if ($cut[0] -lt $oldLine -or $cut[1] -lt $newLine -or ($cut[0] -eq $oldLine -and $cut[1] -eq $newLine)) { continue }
        [pscustomobject]@{ OldStart = $oldLine; OldCount = $cut[0] - $oldLine; NewStart = $newLine; NewCount = $cut[1] - $newLine }
        $oldLine = $cut[0]
        $newLine = $cut[1]
    }
}

function Test-SameTokens($Old, [int]$OldFrom, [int]$OldTo, $New, [int]$NewFrom, [int]$NewTo) {
    if ($OldTo - $OldFrom -ne $NewTo - $NewFrom) { return $false }
    for ($k = 0; $k -lt $OldTo - $OldFrom; $k++) {
        if ($Old.Tokens[$OldFrom + $k] -cne $New.Tokens[$NewFrom + $k]) { return $false }
    }
    return $true
}

function Read-Source([string]$File) {
    $reader = New-Object System.IO.StreamReader($File, (New-Object System.Text.UTF8Encoding($false)), $true)
    try {
        $text = $reader.ReadToEnd()
        return [pscustomobject]@{ Text = $text; Encoding = $reader.CurrentEncoding }
    } finally { $reader.Dispose() }
}

function Invoke-CSharpier([string]$File) {
    Push-Location $workspace
    try {
        Invoke-Native { dotnet csharpier format $File } | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "csharpier failed for $File" }
    } finally { Pop-Location }
}

function Format-File([string]$File) {
    $directory = Split-Path -Parent $File
    if (-not $BaselinePath) {
        Invoke-Native { Invoke-GatedGit -Root $directory -GitArgs 'cat-file', '-e', "HEAD:./$(Split-Path -Leaf $File)" }
        if ($LASTEXITCODE -ne 0) {
            Invoke-CSharpier $File
            return
        }
    }

    $ranges = @(Get-ChangedRanges $directory $File)
    if ($ranges.Count -eq 0) { return }

    $originalBytes = [System.IO.File]::ReadAllBytes($File)
    $original = Read-Source $File
    $formatted = $null
    try {
        Invoke-CSharpier $File
        $formatted = Read-Source $File
    } finally {
        [System.IO.File]::WriteAllBytes($File, $originalBytes)
    }
    if ($formatted.Text -ceq $original.Text) { return }

    $oldLines = Split-Lines $original.Text
    $newLines = Split-Lines $formatted.Text
    $old = Get-Code $oldLines
    $new = Get-Code $newLines

    $blocks = @(Get-Blocks $old $new | Where-Object {
            (Test-Overlap $_.OldStart $_.OldCount $ranges) -and
            (Test-SameTokens $old $old.Before[$_.OldStart] $old.Before[$_.OldStart + $_.OldCount] `
                    $new $new.Before[$_.NewStart] $new.Before[$_.NewStart + $_.NewCount])
        })
    if ($blocks.Count -eq 0) { return }

    $lines = [System.Collections.Generic.List[string]]::new([string[]]$oldLines)
    # Bottom-up, so earlier line numbers stay valid.
    [array]::Reverse($blocks)
    foreach ($block in $blocks) {
        $lines.RemoveRange($block.OldStart, $block.OldCount)
        if ($block.NewCount -gt 0) {
            $replacement = [string[]]$newLines[$block.NewStart..($block.NewStart + $block.NewCount - 1)]
            $lines.InsertRange($block.OldStart, $replacement)
        }
    }

    # Last guard: whatever happened above, never write a file whose code differs from the original.
    $result = Get-Code $lines
    if (-not (Test-SameTokens $old 0 $old.Tokens.Count $result 0 $result.Tokens.Count)) {
        throw "formatting would change the code of $File; the file is left unchanged"
    }
    [System.IO.File]::WriteAllText($File, ($lines -join ''), $original.Encoding)
}

foreach ($item in $Path) {
    $resolved = (Resolve-Path -LiteralPath $item).ProviderPath
    if (Test-Path -LiteralPath $resolved -PathType Container) {
        if ($BaselinePath) { throw '-BaselinePath compares one file, not a folder' }
        $files = Invoke-Native {
            Invoke-GatedGit -Root $resolved -GitArgs '-c', 'core.quotepath=false', 'diff', '--name-only', '--relative', '--diff-filter=d', 'HEAD', '--', '*.cs'
            Invoke-GatedGit -Root $resolved -GitArgs '-c', 'core.quotepath=false', 'ls-files', '--others', '--exclude-standard', '--', '*.cs'
        }
        foreach ($file in $files) { Format-File (Join-Path $resolved $file) }
    } elseif ($resolved -like '*.cs') {
        Format-File $resolved
    }
}
