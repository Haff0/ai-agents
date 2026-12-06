# Plan 082 Phase 11: library for Invoke-ScriptPatch.ps1 (dot-source it; it defines functions only).
# Part 1 (host side): prompt builder, answer extraction, AST validation of the patch script, path rules.
# Part 2 (runtime side): the patch helpers Set-PatchFile, Edit-PatchFile, New-PatchFile, Remove-PatchFile and the
# session that applies them. All writes go to an in-memory overlay and reach the disk only in Complete-PatchSession,
# so a script that fails halfway changes nothing.

$script:PatchHelperSpec = @{
    'Set-PatchFile'    = @{ Required = @('Path', 'Content'); Allowed = @('Path', 'Content') }
    'New-PatchFile'    = @{ Required = @('Path', 'Content'); Allowed = @('Path', 'Content') }
    'Edit-PatchFile'   = @{ Required = @('Path', 'Old', 'New'); Allowed = @('Path', 'Old', 'New') }
    'Remove-PatchFile' = @{ Required = @('Path'); Allowed = @('Path') }
}

# ---------------------------------------------------------------- paths

function Resolve-PatchPath {
    # Returns the full path of a relative path that stays inside Root; throws otherwise.
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][AllowEmptyString()][string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) { throw 'empty path' }
    if ($Path.IndexOf([char]0) -ge 0 -or $Path.Contains(':') -or $Path.StartsWith('~')) { throw "path '$Path' is not a plain relative path" }
    if ([IO.Path]::IsPathRooted($Path) -or $Path.StartsWith('/') -or $Path.StartsWith('\')) { throw "path '$Path' must be relative to the worktree" }
    $rootFull = [IO.Path]::GetFullPath($Root).TrimEnd('\', '/')
    $full = [IO.Path]::GetFullPath((Join-Path $rootFull $Path))
    $prefix = $rootFull + [IO.Path]::DirectorySeparatorChar
    if (-not $full.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw "path '$Path' escapes the worktree" }
    $rel = $full.Substring($prefix.Length)
    foreach ($seg in ($rel -split '[\\/]')) {
        if ($seg -ieq '.git') { throw "path '$Path' touches .git" }
    }
    return $full
}

function Assert-NoReparsePoint {
    param([string]$Root, [string]$Full)
    $rootFull = [IO.Path]::GetFullPath($Root).TrimEnd('\', '/')
    $cur = $Full
    while ($cur.Length -gt $rootFull.Length) {
        if (Test-Path -LiteralPath $cur) {
            $item = Get-Item -LiteralPath $cur -Force
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "path component '$cur' is a link; refused" }
        }
        $cur = Split-Path -Parent $cur
        if (-not $cur) { break }
    }
}

# ---------------------------------------------------------------- prompt and answer

function Get-PatchPrompt {
    param(
        [Parameter(Mandatory)][string]$Task,
        [Parameter(Mandatory)][string]$Root,
        [string[]]$Files = @(),
        [int]$MaxContextChars = 30000
    )
    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.AppendLine('You edit code by writing a PowerShell patch script. You cannot run anything yourself.')
    [void]$sb.AppendLine('Reply with exactly one ```powershell block and nothing else. Use only these commands, named parameters, constant strings (single-quoted or here-strings), paths relative to the repo root with forward slashes:')
    [void]$sb.AppendLine("  Edit-PatchFile -Path 'a/b.cs' -Old '<exact text, must occur exactly once>' -New '<replacement>'")
    [void]$sb.AppendLine("  Set-PatchFile -Path 'a/b.cs' -Content '<whole new content of an existing file>'")
    [void]$sb.AppendLine("  New-PatchFile -Path 'a/c.cs' -Content '<content of a new file>'")
    [void]$sb.AppendLine("  Remove-PatchFile -Path 'a/old.cs'")
    [void]$sb.AppendLine('No variables, pipelines, other commands, .NET calls or expressions; they are rejected before anything runs. Copy -Old text exactly, without the line-number prefix. Prefer small unique -Old snippets. Here-strings (@'' ... ''@) are allowed for multi-line text.')
    [void]$sb.AppendLine()
    [void]$sb.AppendLine('TASK:')
    [void]$sb.AppendLine($Task.Trim())
    $budget = $MaxContextChars
    foreach ($f in $Files) {
        if ($budget -le 0) { [void]$sb.AppendLine(); [void]$sb.AppendLine("FILE $f omitted (context cap reached)"); continue }
        $full = Resolve-PatchPath -Root $Root -Path $f
        if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { [void]$sb.AppendLine(); [void]$sb.AppendLine("FILE $f does not exist yet"); continue }
        $lines = [IO.File]::ReadAllText($full) -split "\r?\n"
        [void]$sb.AppendLine()
        [void]$sb.AppendLine("FILE $f (line numbers are not part of the file):")
        $n = 0
        foreach ($l in $lines) {
            $n++
            $row = ('{0,5}| {1}' -f $n, $l)
            if ($row.Length + 1 -gt $budget) { [void]$sb.AppendLine("... truncated at line $n of $($lines.Count) (context cap)"); $budget = 0; break }
            [void]$sb.AppendLine($row)
            $budget -= ($row.Length + 1)
        }
    }
    return $sb.ToString()
}

function Get-PatchScriptFromAnswer {
    # Returns the body of the single ```powershell block, or throws.
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Answer)
    $found = [regex]::Matches($Answer, '(?s)```(?:powershell|pwsh|ps1)[ \t]*\r?\n(.*?)\r?\n[ \t]*```')
    if ($found.Count -eq 0) { throw 'the answer has no ```powershell block' }
    if ($found.Count -gt 1) { throw "the answer has $($found.Count) code blocks; exactly one is required" }
    return $found[0].Groups[1].Value
}

# ---------------------------------------------------------------- AST validation

function Test-PatchScript {
    # Returns @{ Ok; Errors; Ops }. Nothing is executed. Ops: @{ Op; Path; Chars } per helper call.
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Script, [Parameter(Mandatory)][string]$Root)
    $errors = [System.Collections.Generic.List[string]]::new()
    $ops = [System.Collections.Generic.List[object]]::new()
    $tokens = $null; $parseErrors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseInput($Script, [ref]$tokens, [ref]$parseErrors)
    foreach ($pe in $parseErrors) { $errors.Add("syntax error at line $($pe.Extent.StartLineNumber): $($pe.Message)") }
    if ($errors.Count -gt 0) { return @{ Ok = $false; Errors = @($errors); Ops = @() } }

    $A = 'System.Management.Automation.Language'
    $allowedTypes = @("$A.ScriptBlockAst", "$A.NamedBlockAst", "$A.PipelineAst", "$A.CommandAst", "$A.CommandParameterAst", "$A.StringConstantExpressionAst")
    foreach ($node in $ast.FindAll({ $true }, $true)) {
        $t = $node.GetType().FullName
        if ($allowedTypes -notcontains $t) {
            $txt = $node.Extent.Text; if ($txt.Length -gt 60) { $txt = $txt.Substring(0, 60) + '...' }
            $errors.Add("not allowed (line $($node.Extent.StartLineNumber)): $($node.GetType().Name) '$txt'")
        }
    }
    if ($errors.Count -gt 0) { return @{ Ok = $false; Errors = @($errors | Select-Object -First 8); Ops = @() } }

    if ($ast.ParamBlock -or $ast.BeginBlock -or $ast.ProcessBlock -or $ast.DynamicParamBlock -or $ast.CleanBlock) {
        return @{ Ok = $false; Errors = @('param/begin/process/clean blocks are not allowed'); Ops = @() }
    }
    foreach ($st in $ast.EndBlock.Statements) {
        if ($st -isnot [System.Management.Automation.Language.PipelineAst] -or $st.PipelineElements.Count -ne 1 -or
            $st.PipelineElements[0] -isnot [System.Management.Automation.Language.CommandAst]) {
            $errors.Add("line $($st.Extent.StartLineNumber): only single patch commands are allowed (no pipelines or expressions)")
            continue
        }
        $cmd = $st.PipelineElements[0]
        $line = $cmd.Extent.StartLineNumber
        if ($cmd.InvocationOperator -ne [System.Management.Automation.Language.TokenKind]::Unknown) { $errors.Add("line ${line}: '&' and dot-sourcing are not allowed"); continue }
        if ($cmd.Redirections.Count -gt 0) { $errors.Add("line ${line}: redirection is not allowed"); continue }
        $name = $cmd.GetCommandName()
        $canonical = @($script:PatchHelperSpec.Keys | Where-Object { $_ -ieq $name }) | Select-Object -First 1
        if (-not $canonical) { $errors.Add("line ${line}: command '$name' is not allowed (only $(($script:PatchHelperSpec.Keys | Sort-Object) -join ', '))"); continue }
        $spec = $script:PatchHelperSpec[$canonical]
        $vals = @{}
        $els = @($cmd.CommandElements | Select-Object -Skip 1)
        $i = 0; $bad = $false
        while ($i -lt $els.Count) {
            $e = $els[$i]
            if ($e -isnot [System.Management.Automation.Language.CommandParameterAst]) { $errors.Add("line ${line}: positional argument; use named parameters"); $bad = $true; break }
            $pn = @($spec.Allowed | Where-Object { $_ -ieq $e.ParameterName }) | Select-Object -First 1
            if (-not $pn) { $errors.Add("line ${line}: parameter -$($e.ParameterName) is not allowed for $canonical"); $bad = $true; break }
            if ($vals.ContainsKey($pn)) { $errors.Add("line ${line}: parameter -$pn given twice"); $bad = $true; break }
            if ($e.Argument) { $valNode = $e.Argument; $i++ }
            else {
                if ($i + 1 -ge $els.Count -or $els[$i + 1] -isnot [System.Management.Automation.Language.StringConstantExpressionAst]) {
                    $errors.Add("line ${line}: -$pn needs a constant string value"); $bad = $true; break
                }
                $valNode = $els[$i + 1]; $i += 2
            }
            if ($valNode -isnot [System.Management.Automation.Language.StringConstantExpressionAst]) { $errors.Add("line ${line}: -$pn must be a constant string"); $bad = $true; break }
            $vals[$pn] = $valNode.Value
        }
        if ($bad) { continue }
        $missing = @($spec.Required | Where-Object { -not $vals.ContainsKey($_) })
        if ($missing.Count -gt 0) { $errors.Add("line ${line}: $canonical is missing -$($missing -join ', -')"); continue }
        if ($canonical -eq 'Edit-PatchFile' -and [string]::IsNullOrEmpty($vals['Old'])) { $errors.Add("line ${line}: -Old must not be empty"); continue }
        try { [void](Resolve-PatchPath -Root $Root -Path $vals['Path']) } catch { $errors.Add("line ${line}: $($_.Exception.Message)"); continue }
        $chars = 0; foreach ($k in 'Content', 'New') { if ($vals.ContainsKey($k)) { $chars += $vals[$k].Length } }
        $ops.Add(@{ Op = $canonical; Path = $vals['Path']; Chars = $chars })
    }
    if ($errors.Count -eq 0 -and $ops.Count -eq 0) { $errors.Add('the script contains no patch command') }
    return @{ Ok = ($errors.Count -eq 0); Errors = @($errors | Select-Object -First 8); Ops = @($ops) }
}

# ---------------------------------------------------------------- runtime helpers

function Start-PatchSession {
    param([Parameter(Mandatory)][string]$Root, [switch]$DryRun)
    $script:PatchRoot = [IO.Path]::GetFullPath($Root).TrimEnd('\', '/')
    $script:PatchDry = [bool]$DryRun
    $script:PatchOverlay = @{}
    $script:PatchOpCount = 0
}

function Get-PatchState {
    # Current state of a file: @{ Text; Bom; Exists } from the overlay or the disk.
    param([string]$Full)
    if ($script:PatchOverlay.ContainsKey($Full)) { return $script:PatchOverlay[$Full] }
    if (Test-Path -LiteralPath $Full -PathType Leaf) {
        $bytes = [IO.File]::ReadAllBytes($Full)
        $bom = ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)
        $text = [Text.UTF8Encoding]::new($false).GetString($bytes, $(if ($bom) { 3 } else { 0 }), $bytes.Length - $(if ($bom) { 3 } else { 0 }))
        return @{ Text = $text; Bom = $bom; Exists = $true }
    }
    return @{ Text = $null; Bom = $false; Exists = $false }
}

function Resolve-PatchTarget {
    param([string]$Path)
    if (-not $script:PatchRoot) { throw 'no patch session' }
    $full = Resolve-PatchPath -Root $script:PatchRoot -Path $Path
    Assert-NoReparsePoint -Root $script:PatchRoot -Full $full
    return $full
}

function Write-PatchOp {
    param([string]$Op, [string]$Path)
    $script:PatchOpCount++
    [Console]::Out.WriteLine('PATCH-OP ' + (@{ op = $Op; path = $Path } | ConvertTo-Json -Compress))
}

function Get-NearestLines {
    # Lines of Text most similar to the first non-blank line of Probe (bigram Dice), as '12: text'.
    param([string]$Text, [string]$Probe, [int]$Count = 3)
    $probeLine = ($Probe -split "\r?\n" | Where-Object { $_.Trim() } | Select-Object -First 1)
    if (-not $probeLine) { return @() }
    $bg = { param($s) $s = $s.Trim().ToLowerInvariant(); $h = @{}; for ($i = 0; $i -lt $s.Length - 1; $i++) { $h[$s.Substring($i, 2)] = 1 }; $h }
    $p = & $bg $probeLine
    $scored = [System.Collections.Generic.List[object]]::new()
    $n = 0
    foreach ($l in ($Text -split "\r?\n")) {
        $n++
        if (-not $l.Trim()) { continue }
        $b = & $bg $l
        $common = 0; foreach ($k in $b.Keys) { if ($p.ContainsKey($k)) { $common++ } }
        $den = $b.Count + $p.Count
        if ($den -gt 0 -and $common -gt 0) { $scored.Add(@{ N = $n; L = $l.Trim(); S = (2.0 * $common / $den) }) }
    }
    return @($scored | Sort-Object { -$_.S } | Select-Object -First $Count | ForEach-Object {
            $t = $_.L; if ($t.Length -gt 140) { $t = $t.Substring(0, 140) + '...' }
            "$($_.N): $t"
        })
}

function Set-PatchState {
    param([string]$Full, $Text, [bool]$Bom)
    $script:PatchOverlay[$Full] = @{ Text = $Text; Bom = $Bom; Exists = ($null -ne $Text) }
}

function Edit-PatchFile {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Old, [Parameter(Mandatory)][AllowEmptyString()][string]$New)
    $full = Resolve-PatchTarget $Path
    $st = Get-PatchState $full
    if (-not $st.Exists) { throw "Edit-PatchFile: $Path does not exist" }
    if ($Old.Length -eq 0) { throw "Edit-PatchFile: $Path -Old is empty" }
    $text = $st.Text
    $crlf = $text.Contains("`r`n")
    $o = $Old -replace "`r?`n", $(if ($crlf) { "`r`n" } else { "`n" })
    $nw = $New -replace "`r?`n", $(if ($crlf) { "`r`n" } else { "`n" })
    $idx = @(); $pos = 0
    while (($j = $text.IndexOf($o, $pos, [StringComparison]::Ordinal)) -ge 0) { $idx += $j; $pos = $j + $o.Length }
    if ($idx.Count -eq 0) {
        $near = Get-NearestLines -Text $text -Probe $Old
        $msg = "Edit-PatchFile: $Path -Old text not found"
        if ($near.Count -gt 0) { $msg += '; nearest lines: ' + ($near -join ' | ') }
        throw $msg
    }
    if ($idx.Count -gt 1) {
        $lineNos = @($idx | ForEach-Object { 1 + ($text.Substring(0, $_) -split "`n").Count - 1 } | Select-Object -First 5)
        throw "Edit-PatchFile: $Path -Old text occurs $($idx.Count) times (lines $($lineNos -join ', ')); include more context so it is unique"
    }
    Set-PatchState -Full $full -Text ($text.Substring(0, $idx[0]) + $nw + $text.Substring($idx[0] + $o.Length)) -Bom $st.Bom
    Write-PatchOp 'edit' $Path
}

function Set-PatchFile {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][AllowEmptyString()][string]$Content)
    $full = Resolve-PatchTarget $Path
    $st = Get-PatchState $full
    if (-not $st.Exists) { throw "Set-PatchFile: $Path does not exist (use New-PatchFile)" }
    Set-PatchState -Full $full -Text $Content -Bom $st.Bom
    Write-PatchOp 'set' $Path
}

function New-PatchFile {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][AllowEmptyString()][string]$Content)
    $full = Resolve-PatchTarget $Path
    if ((Get-PatchState $full).Exists) { throw "New-PatchFile: $Path already exists (use Set-PatchFile or Edit-PatchFile)" }
    Set-PatchState -Full $full -Text $Content -Bom $false
    Write-PatchOp 'new' $Path
}

function Remove-PatchFile {
    param([Parameter(Mandatory)][string]$Path)
    $full = Resolve-PatchTarget $Path
    if (-not (Get-PatchState $full).Exists) { throw "Remove-PatchFile: $Path does not exist" }
    if (Test-Path -LiteralPath $full -PathType Container) { throw "Remove-PatchFile: $Path is a directory" }
    Set-PatchState -Full $full -Text $null -Bom $false
    Write-PatchOp 'remove' $Path
}

function Complete-PatchSession {
    # Writes the overlay to disk unless the session is a dry run.
    if ($script:PatchDry) { return }
    # Check every target again right before writing, so a link created after the helper ran cannot redirect a write.
    foreach ($full in $script:PatchOverlay.Keys) { Assert-NoReparsePoint -Root $script:PatchRoot -Full $full }
    foreach ($full in $script:PatchOverlay.Keys) {
        $st = $script:PatchOverlay[$full]
        if ($null -eq $st.Text) { Remove-Item -LiteralPath $full -Force; continue }
        $dir = Split-Path -Parent $full
        if (-not (Test-Path -LiteralPath $dir)) { [void](New-Item -ItemType Directory -Force -Path $dir) }
        [IO.File]::WriteAllText($full, $st.Text, [Text.UTF8Encoding]::new([bool]$st.Bom))
    }
}
