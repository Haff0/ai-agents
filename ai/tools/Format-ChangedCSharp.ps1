<#
Formats with CSharpier only the lines of .cs files that differ from HEAD.
A new file (not in HEAD) is formatted whole. Unchanged lines of an existing file stay as they are.

  ./ai/tools/Format-ChangedCSharp.ps1 <file or folder> [...]

CSharpier cannot format a range, so each file is formatted whole, then only the formatter hunks
that overlap the Git changes are kept. A hunk that also covers neighbouring lines is kept entirely,
because splitting it could break the code.
#>
param(
    [Parameter(Mandatory = $true, ValueFromRemainingArguments = $true)]
    [string[]]$Path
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

# Line ranges of the working file that differ from HEAD. A pure deletion gives an empty range
# (Start = End + 1), so only a formatter hunk spanning that exact point matches it.
function Get-ChangedRanges([string]$Directory, [string]$File) {
    $diff = Invoke-Native { Invoke-GatedGit -Root $Directory -GitArgs 'diff', '--no-color', '--no-ext-diff', '-U0', 'HEAD', '--', $File }
    if ($LASTEXITCODE -ne 0) { throw "git diff failed for $File" }
    foreach ($hunk in Get-Hunks $diff) {
        if ($hunk.NewCount -eq 0) {
            [pscustomobject]@{ Start = $hunk.NewStart + 1; End = $hunk.NewStart }
        } else {
            [pscustomobject]@{ Start = $hunk.NewStart; End = $hunk.NewStart + $hunk.NewCount - 1 }
        }
    }
}

function Test-Overlap($Hunk, $Ranges) {
    foreach ($range in $Ranges) {
        if ($Hunk.OldCount -eq 0) {
            # Insertion after line OldStart.
            if ($Hunk.OldStart -ge $range.Start - 1 -and $Hunk.OldStart -le $range.End) { return $true }
        } elseif ($Hunk.OldStart -le $range.End -and $Hunk.OldStart + $Hunk.OldCount - 1 -ge $range.Start) {
            return $true
        }
    }
    return $false
}

function Split-Lines([string]$Text) {
    return , @([regex]::Split($Text, '(?<=\n)') | Where-Object { $_ -ne '' })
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
    Invoke-Native { Invoke-GatedGit -Root $directory -GitArgs 'cat-file', '-e', "HEAD:./$(Split-Path -Leaf $File)" }
    if ($LASTEXITCODE -ne 0) {
        Invoke-CSharpier $File
        return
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

    $before = [System.IO.Path]::GetTempFileName()
    $after = [System.IO.Path]::GetTempFileName()
    try {
        [System.IO.File]::WriteAllText($before, $original.Text, $original.Encoding)
        [System.IO.File]::WriteAllText($after, $formatted.Text, $original.Encoding)
        $diff = Invoke-Native {
            Invoke-GatedGit -GitArgs '-c', 'core.autocrlf=false', '-c', 'core.safecrlf=false', 'diff', '--no-index', '--no-color', '--no-ext-diff',
            '--diff-algorithm=histogram', '-U0', '--', $before, $after
        }
        if ($LASTEXITCODE -gt 1) { throw "git diff --no-index failed for $File" }
    } finally {
        Remove-Item -LiteralPath $before, $after -Force -ErrorAction SilentlyContinue
    }

    $hunks = @(Get-Hunks $diff | Where-Object { Test-Overlap $_ $ranges })
    if ($hunks.Count -eq 0) { return }

    $lines = [System.Collections.Generic.List[string]]::new([string[]](Split-Lines $original.Text))
    $newLines = Split-Lines $formatted.Text
    # Bottom-up, so earlier line numbers stay valid.
    [array]::Reverse($hunks)
    foreach ($hunk in $hunks) {
        $index = if ($hunk.OldCount -eq 0) { $hunk.OldStart } else { $hunk.OldStart - 1 }
        $lines.RemoveRange($index, $hunk.OldCount)
        if ($hunk.NewCount -gt 0) {
            $replacement = [string[]]$newLines[($hunk.NewStart - 1)..($hunk.NewStart + $hunk.NewCount - 2)]
            $lines.InsertRange($index, $replacement)
        }
    }
    [System.IO.File]::WriteAllText($File, ($lines -join ''), $original.Encoding)
}

foreach ($item in $Path) {
    $resolved = (Resolve-Path -LiteralPath $item).ProviderPath
    if (Test-Path -LiteralPath $resolved -PathType Container) {
        $files = Invoke-Native {
            Invoke-GatedGit -Root $resolved -GitArgs '-c', 'core.quotepath=false', 'diff', '--name-only', '--relative', '--diff-filter=d', 'HEAD', '--', '*.cs'
            Invoke-GatedGit -Root $resolved -GitArgs '-c', 'core.quotepath=false', 'ls-files', '--others', '--exclude-standard', '--', '*.cs'
        }
        foreach ($file in $files) { Format-File (Join-Path $resolved $file) }
    } elseif ($resolved -like '*.cs') {
        Format-File $resolved
    }
}
