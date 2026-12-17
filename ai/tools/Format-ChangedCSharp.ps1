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

When the old version mixes CRLF and LF, line endings are restored afterwards: unchanged lines get their
old ending, changed and new lines get the ending most old lines have. Pure CRLF or LF files are left alone.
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

# Hunks of the working file against HEAD (or against the baseline file). A different line ending alone
# is no change: an editor can rewrite every ending of a file that mixes them.
function Get-BaselineHunks([string]$Directory, [string]$File) {
    if ($BaselinePath) { return Get-FileHunks (Resolve-Path -LiteralPath $BaselinePath).ProviderPath $File }
    $diff = Invoke-Native { Invoke-GatedGit -Root $Directory -GitArgs 'diff', '--no-color', '--no-ext-diff', '--ignore-cr-at-eol', '-U0', 'HEAD', '--', $File }
    if ($LASTEXITCODE -ne 0) { throw "git diff failed for $File" }
    Get-Hunks $diff
}

# Line ranges of the working file that differ. A pure deletion gives an empty range (Start = End + 1),
# so only a block spanning that exact point matches it.
function Get-ChangedRanges([string]$Directory, [string]$File) {
    foreach ($hunk in @(Get-BaselineHunks $Directory $File)) {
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

$configNames = '.csharpierrc', '.csharpierrc.json', '.csharpierrc.yaml', '.csharpierrc.yml', '.editorconfig'
$repoConfigs = @{}

function Get-IndentedLineCount([string]$Root, [string]$Pattern) {
    $counts = Invoke-Native { Invoke-GatedGit -Root $Root -GitArgs 'grep', '-c', '-I', '-P', $Pattern, 'HEAD', '--', '*.cs' }
    $sum = 0
    foreach ($line in $counts) { if ($line -match ':(\d+)$') { $sum += [int]$Matches[1] } }
    return $sum
}

# The workspace settings with the indentation most committed .cs lines of the repo use; $null when it has none.
function New-RepoConfig([string]$Root) {
    $tabs = Get-IndentedLineCount $Root '^\t'
    $spaces = Get-IndentedLineCount $Root '^ {2}'
    if ($tabs -eq 0 -and $spaces -eq 0) { return $null }
    $useTabs = if ($tabs -gt $spaces) { 'true' } else { 'false' }
    $settings = (Get-Content -LiteralPath (Join-Path $workspace '.csharpierrc.yaml')) -replace '^useTabs:.*', "useTabs: $useTabs"
    $config = Join-Path ([System.IO.Path]::GetTempPath()) "csharpier-$([guid]::NewGuid().ToString('N')).yaml"
    Set-Content -LiteralPath $config -Value $settings -Encoding utf8NoBOM
    return $config
}

# CSharpier takes the nearest config up the folders, so a repo under src/ or worktree/ without its own
# would get the workspace's .csharpierrc.yaml (spaces) even when its code is indented with tabs. Such a
# repo gets a config that keeps its own indentation. $null: CSharpier finds the right config itself.
function Get-RepoConfig([string]$File) {
    $directory = Split-Path -Parent $File
    $top = Invoke-Native { Invoke-GatedGit -Root $directory -GitArgs 'rev-parse', '--show-toplevel' }
    if ($LASTEXITCODE -ne 0 -or -not $top) { return $null }
    $root = (Resolve-Path -LiteralPath $top).ProviderPath.TrimEnd('\')
    if ($root -eq $workspace.TrimEnd('\')) { return $null }
    for ($dir = $directory; $dir -and $dir.Length -ge $root.Length; $dir = Split-Path -Parent $dir) {
        foreach ($name in $configNames) { if (Test-Path -LiteralPath (Join-Path $dir $name)) { return $null } }
    }
    if (-not $repoConfigs.ContainsKey($root)) { $repoConfigs[$root] = New-RepoConfig $root }
    return $repoConfigs[$root]
}

function Invoke-CSharpier([string]$File) {
    $config = Get-RepoConfig $File
    $arguments = @('csharpier', 'format', $File) + $(if ($config) { '--config-path', $config })
    Push-Location $workspace
    try {
        Invoke-Native { dotnet @arguments } | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "csharpier failed for $File" }
    } finally { Pop-Location }
}

function Test-NewFile([string]$File) {
    if ($BaselinePath) { return $false }
    $directory = Split-Path -Parent $File
    Invoke-Native { Invoke-GatedGit -Root $directory -GitArgs 'cat-file', '-e', "HEAD:./$(Split-Path -Leaf $File)" }
    return $LASTEXITCODE -ne 0
}

function Format-File([string]$File) {
    $directory = Split-Path -Parent $File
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

# One char per byte, so rewriting line endings keeps every other byte, whatever the encoding.
$bytesAsText = [System.Text.Encoding]::GetEncoding(28591)

# Numbers of the HEAD lines that end with a CR, or with -Filter '-v' of those that do not.
function Get-HeadLineNumbers([string]$Directory, [string]$File, [string[]]$Filter) {
    $pathspec = ":(literal)$(Split-Path -Leaf $File)"
    $found = Invoke-Native {
        Invoke-GatedGit -Root $Directory -GitArgs (@('grep', '-n', '-I', '--no-color', '-P') + $Filter + @('\r$', 'HEAD', '--', $pathspec))
    }
    if ($LASTEXITCODE -gt 1) { throw "git grep failed for $File" }
    foreach ($line in $found) {
        if ($line -match '^HEAD:[^:]+:(\d+):') { [int]$Matches[1] }
    }
}

# The line endings of the old version: the numbers of its CRLF lines and which ending most lines have.
# $null when it does not mix CRLF and LF, because there is nothing to restore then.
function Get-BaselineEndings([string]$Directory, [string]$File) {
    if ($BaselinePath) {
        $lines = Split-Lines $bytesAsText.GetString([System.IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $BaselinePath).ProviderPath))
        $crlf = @(for ($i = 0; $i -lt $lines.Count; $i++) { if ($lines[$i].EndsWith("`r`n")) { $i + 1 } })
        $lfCount = @($lines | Where-Object { $_.EndsWith("`n") }).Count - $crlf.Count
    } else {
        $crlf = @(Get-HeadLineNumbers $Directory $File @())
        if ($crlf.Count -eq 0) { return $null }
        $lfCount = @(Get-HeadLineNumbers $Directory $File '-v').Count
    }
    if ($crlf.Count -eq 0 -or $lfCount -eq 0) { return $null }
    return [pscustomobject]@{
        Crlf       = [System.Collections.Generic.HashSet[int]]::new([int[]]$crlf)
        MostlyCrlf = $crlf.Count -ge $lfCount
    }
}

# Maps the number of each line that no hunk touches to its number in the old version.
function Get-LineMap($Hunks, [int]$LineCount) {
    $map = @{}
    $old = 1
    $new = 1
    foreach ($hunk in $Hunks) {
        $oldStart = if ($hunk.OldCount -eq 0) { $hunk.OldStart + 1 } else { $hunk.OldStart }
        $newStart = if ($hunk.NewCount -eq 0) { $hunk.NewStart + 1 } else { $hunk.NewStart }
        while ($new -lt $newStart) { $map[$new] = $old; $new++; $old++ }
        $old = $oldStart + $hunk.OldCount
        $new = $newStart + $hunk.NewCount
    }
    while ($new -le $LineCount) { $map[$new] = $old; $new++; $old++ }
    return $map
}

# An editor can rewrite every ending of a file that mixes CRLF and LF. Unchanged lines get their old
# ending back; changed and new lines get the ending most old lines have. Only line endings are written.
function Restore-LineEndings([string]$File) {
    $directory = Split-Path -Parent $File
    $endings = Get-BaselineEndings $directory $File
    if (-not $endings) { return }
    $text = $bytesAsText.GetString([System.IO.File]::ReadAllBytes($File))
    if ($text.Contains([string][char]0)) { return }

    $lines = Split-Lines $text
    $map = Get-LineMap @(Get-BaselineHunks $directory $File) $lines.Count
    $restored = -join @(
        for ($i = 0; $i -lt $lines.Count; $i++) {
            $line = $lines[$i]
            if (-not $line.EndsWith("`n")) { $line; continue }
            $oldNumber = $map[$i + 1]
            $isCrlf = if ($oldNumber) { $endings.Crlf.Contains($oldNumber) } else { $endings.MostlyCrlf }
            ($line -replace '\r?\n$', '') + $(if ($isCrlf) { "`r`n" } else { "`n" })
        }
    )
    if ($restored -ceq $text) { return }
    if (($restored -replace '\r?\n', "`n") -cne ($text -replace '\r?\n', "`n")) {
        throw "restoring line endings would change the content of $File; the file is left unchanged"
    }
    [System.IO.File]::WriteAllBytes($File, $bytesAsText.GetBytes($restored))
}

# A new file is formatted whole. An existing one is formatted where it changed and then gets its line
# endings back, also when the formatter failed.
function Update-File([string]$File) {
    if (Test-NewFile $File) {
        Invoke-CSharpier $File
        return
    }
    try { Format-File $File } finally { Restore-LineEndings $File }
}

try {
    foreach ($item in $Path) {
        $resolved = (Resolve-Path -LiteralPath $item).ProviderPath
        if (Test-Path -LiteralPath $resolved -PathType Container) {
            if ($BaselinePath) { throw '-BaselinePath compares one file, not a folder' }
            $files = Invoke-Native {
                Invoke-GatedGit -Root $resolved -GitArgs '-c', 'core.quotepath=false', 'diff', '--name-only', '--relative', '--diff-filter=d', 'HEAD', '--', '*.cs'
                Invoke-GatedGit -Root $resolved -GitArgs '-c', 'core.quotepath=false', 'ls-files', '--others', '--exclude-standard', '--', '*.cs'
            }
            foreach ($file in $files) { Update-File (Join-Path $resolved $file) }
        } elseif ($resolved -like '*.cs') {
            Update-File $resolved
        }
    }
} finally {
    $repoConfigs.Values | Where-Object { $_ } | ForEach-Object { Remove-Item -LiteralPath $_ -Force -ErrorAction SilentlyContinue }
}
