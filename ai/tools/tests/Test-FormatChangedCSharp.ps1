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
    $result = Format-Fixture $mixed $plain
    Check 'only line endings differ: nothing is formatted' ($result -ceq $plain) $result

    $edited = Edit-Line $plain 'var first = 1;' 'var   first=10;'
    $expected = Edit-Line $plain 'var first = 1;' 'var first = 10;'
    $result = Format-Fixture $mixed $edited
    Check 'mixed line endings: only the edited line is formatted' ($result -ceq $expected) $result

    $windows = $plain.Replace("`n", "`r`n")
    $edited = Edit-Line $windows 'var first = 1;' 'var   first=10;'
    $expected = Edit-Line $windows 'var first = 1;' 'var first = 10;'
    $result = Format-Fixture $windows $edited
    Check 'CRLF line endings are kept' ($result -ceq $expected) $result
}
finally { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue }
if ($failures -gt 0) { Write-Host "$failures check(s) FAILED"; exit 1 }
Write-Host 'All checks passed'
