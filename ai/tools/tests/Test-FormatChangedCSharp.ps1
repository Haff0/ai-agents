# Test of ai/tools/Format-ChangedCSharp.ps1: formatting the changed lines must never drop or duplicate code.
# Uses -BaselinePath in a temp folder, so it needs no Git repository. Needs the pinned CSharpier tool.
# Run only when asked (ai/rules/build-test.md):  pwsh -NoProfile -File ai/tools/tests/Test-FormatChangedCSharp.ps1
$ErrorActionPreference = 'Stop'
$script = Join-Path $PSScriptRoot '..\Format-ChangedCSharp.ps1'
$dir = Join-Path ([IO.Path]::GetTempPath()) ('csharp-format-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $dir | Out-Null
try {
    [IO.File]::WriteAllText((Join-Path $dir '.editorconfig'), "root = true`n")
    $failures = 0
    function Check([string]$Name, [bool]$Ok, $Detail = '') { if ($Ok) { Write-Host "PASS  $Name" } else { Write-Host "FAIL  $Name`n$Detail"; $script:failures++ } }
    # Replaces exactly one line of a fixture; fails loudly when the fixture no longer has it.
    function Edit-Line([string]$Text, [string]$Line, [string]$Replacement) {
        if (-not $Text.Contains($Line)) { throw "fixture has no line '$Line'" }
        return $Text.Replace($Line, $Replacement)
    }
    function Format-Fixture([string]$Baseline, [string]$Edited) {
        $baselineFile = Join-Path $dir 'Baseline.txt'
        $file = Join-Path $dir 'Sample.cs'
        [IO.File]::WriteAllText($baselineFile, $Baseline)
        [IO.File]::WriteAllText($file, $Edited)
        # Run from the temp folder: a .gitattributes around the working directory would hide line ending changes.
        Push-Location $dir
        try { $out = pwsh -NoProfile -File $script -BaselinePath $baselineFile $file 2>&1 }
        finally { Pop-Location }
        if ($LASTEXITCODE -ne 0) { throw "the formatter failed: $($out -join "`n")" }
        return [IO.File]::ReadAllText($file)
    }

    # A tab-indented file with unsorted usings: the formatter wants to change every line of it. "~" stands for a tab.
    $tabbed = (@'
using Sample.Web;
using System;
using System.Linq;

namespace Sample.Helpers
{
~public class UserResolver
~{
~~private readonly IContext _context;
~~public UserResolver(IContext context)
~~{
~~~_context = context;
~~}
~~
~~public string GetEmail()
~~{
~~~try
~~~{
~~~~var email = _context.User?.Claims.FirstOrDefault()?.Value ?? "";
~~~~return email;
~~~}
~~~catch (Exception)
~~~{
~~~~// ignored
~~~}

~~~return string.Empty;
~~}

~~public string GetBranch()
~~{
~~~return string.Empty;
        }
~}
}
'@ -replace "`r", '').Replace('~', "`t") + "`n"

    $edited = Edit-Line $tabbed "`t`t`t`tvar email = _context.User?.Claims.FirstOrDefault()?.Value ?? `"`";" "`t`t`t`tvar user = _context.User;"
    $edited = Edit-Line $edited "`t`t`t`treturn email;" "`t`t`t`treturn user?.Find(`"sub`")?.Value ?? `"`";"
    $expected = Edit-Line $edited "`t`t`t`tvar user = _context.User;" '                var user = _context.User;'
    $expected = Edit-Line $expected "`t`t`t`treturn user?.Find" '                return user?.Find'
    $result = Format-Fixture $tabbed $edited
    Check 'two edited lines in a tab file: only they are formatted, the method stays whole' ($result -ceq $expected) $result

    $edited = Edit-Line $tabbed 'using Sample.Web;' 'using Sample.Web.Http;'
    $result = Format-Fixture $tabbed $edited
    Check 'edited using that the formatter would move: no line is lost or duplicated' ($result -ceq $edited) $result

    $plain = @'
class Sample
{
    void Run()
    {
        var  untouched=1;
        var first = 1;
        var  alsoUntouched=2;
    }
}
'@ -replace "`r", ''

    $edited = Edit-Line $plain 'var first = 1;' 'var   first=10;'
    $expected = Edit-Line $plain 'var first = 1;' 'var first = 10;'
    $result = Format-Fixture $plain $edited
    Check 'unchanged neighbour lines are not reformatted' ($result -ceq $expected) $result

    $long = 'var first = new Options { FirstName = "first value", SecondName = "second value", ThirdName = "third value" };'
    $wrapped = @'
var first = new Options
        {
            FirstName = "first value",
            SecondName = "second value",
            ThirdName = "third value",
        };
'@ -replace "`r", ''
    $edited = Edit-Line $plain 'var first = 1;' $long
    $expected = Edit-Line $plain 'var first = 1;' $wrapped
    $result = Format-Fixture $plain $edited
    Check 'one line wrapped into several, with the added trailing comma' ($result -ceq $expected) $result

    $edited = Edit-Line $plain "        var first = 1;`n" ''
    $result = Format-Fixture $plain $edited
    Check 'deleted line: nothing else changes' ($result -ceq $edited) $result

    # The old version ends some untouched lines with CRLF; an editor rewrote the whole file with LF.
    $mixed = Edit-Line $plain "var  untouched=1;`n" "var  untouched=1;`r`n"
    $mixed = Edit-Line $mixed "var  alsoUntouched=2;`n" "var  alsoUntouched=2;`r`n"
    # Detail text that shows the line endings.
    function Show([string]$Text) { return $Text.Replace("`r", '\r') }

    $result = Format-Fixture $mixed $plain
    Check 'only line endings differ: the old endings come back, nothing is formatted' ($result -ceq $mixed) (Show $result)

    $edited = Edit-Line $plain 'var first = 1;' 'var   first=10;'
    $expected = Edit-Line $mixed 'var first = 1;' 'var first = 10;'
    $result = Format-Fixture $mixed $edited
    Check 'mixed line endings: the edited line is formatted, the others get their endings back' ($result -ceq $expected) (Show $result)

    # Two lines are added above the first CRLF line and one is removed above the second, so line numbers shift.
    $added = "        var added = 3;`n        var more = 4;`n"
    $edited = Edit-Line $plain '        var  untouched=1;' ($added + '        var  untouched=1;')
    $edited = Edit-Line $edited "        var first = 1;`n" ''
    $expected = Edit-Line $mixed '        var  untouched=1;' ($added + '        var  untouched=1;')
    $expected = Edit-Line $expected "        var first = 1;`n" ''
    $result = Format-Fixture $mixed $edited
    Check 'mixed line endings: moved lines keep their endings, new lines get the common one' ($result -ceq $expected) (Show $result)

    # Mostly CRLF with one LF line; the editor rewrote the whole file with CRLF.
    $mostlyCrlf = Edit-Line $plain.Replace("`n", "`r`n") "var  untouched=1;`r`n" "var  untouched=1;`n"
    $edited = Edit-Line $plain.Replace("`n", "`r`n") 'var first = 1;' "var first = 10;`r`n        var added = 3;"
    $expected = Edit-Line $mostlyCrlf 'var first = 1;' "var first = 10;`r`n        var added = 3;"
    $result = Format-Fixture $mostlyCrlf $edited
    Check 'mostly CRLF: the LF line stays LF, changed and new lines are CRLF' ($result -ceq $expected) (Show $result)

    # Non-ASCII text, a byte order mark and a missing final newline survive the restore byte for byte.
    $marked = [string][char]0xFEFF + (Edit-Line $mixed 'class Sample' ('// ' + [char]0x00E9 + [char]0x4E2D + "`nclass Sample")).TrimEnd("`n")
    $baselineBytes = [Text.Encoding]::UTF8.GetBytes($marked)
    [IO.File]::WriteAllBytes((Join-Path $dir 'Marked.txt'), $baselineBytes)
    [IO.File]::WriteAllBytes((Join-Path $dir 'Marked.cs'), [Text.Encoding]::UTF8.GetBytes($marked.Replace("`r", '')))
    Push-Location $dir
    try { $out = pwsh -NoProfile -File $script -BaselinePath (Join-Path $dir 'Marked.txt') (Join-Path $dir 'Marked.cs') 2>&1 }
    finally { Pop-Location }
    if ($LASTEXITCODE -ne 0) { throw "the formatter failed: $($out -join "`n")" }
    $resultBytes = [IO.File]::ReadAllBytes((Join-Path $dir 'Marked.cs'))
    Check 'byte order mark, non-ASCII text and missing final newline are kept' (
        [Convert]::ToBase64String($resultBytes) -ceq [Convert]::ToBase64String($baselineBytes)) (Show ([Text.Encoding]::UTF8.GetString($resultBytes)))

    $windows = $plain.Replace("`n", "`r`n")
    $edited = Edit-Line $windows 'var first = 1;' 'var   first=10;'
    $expected = Edit-Line $windows 'var first = 1;' 'var first = 10;'
    $result = Format-Fixture $windows $edited
    Check 'CRLF line endings are kept' ($result -ceq $expected) $result
}
finally { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue }
if ($failures -gt 0) { Write-Host "$failures check(s) FAILED"; exit 1 }
Write-Host 'All checks passed'
